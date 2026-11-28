using System;
using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class RemoteServer
{
    private readonly ExtensionBridgeController _extBridge = new();
    private WebSocket? _activeExtSocket;
    private readonly object _extSocketSync = new();

    private async Task<bool> TryHandleExtensionGetAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (!string.Equals(req.Path, "/api/axiom/state", StringComparison.Ordinal))
            return false;

        await HttpHelper.WriteJsonAsync(stream, 200, "OK", _extBridge.GetState(), ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryHandleExtensionPostAsync(NetworkStream stream, string path, JsonElement root, CancellationToken ct)
    {
        if (!string.Equals(path, "/api/axiom/command", StringComparison.Ordinal))
            return false;

        var (valid, dispatched, immediateAck) = await _extBridge.TryDispatchCommandAsync(root, ct).ConfigureAwait(false);
        if (!valid)
        {
            await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { ok = false, ack = immediateAck }, ct).ConfigureAwait(false);
            return true;
        }

        if (immediateAck != null)
        {
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = immediateAck.Ok, dispatched = false, ack = immediateAck }, ct).ConfigureAwait(false);
            return true;
        }

        await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, dispatched }, ct).ConfigureAwait(false);
        return true;
    }

    private async Task HandlePhoneAxiomCommandAsync(WsClient sender, JsonElement root)
    {
        var (_, _, immediateAck) = await _extBridge.TryDispatchCommandAsync(root, CancellationToken.None).ConfigureAwait(false);
        if (immediateAck != null)
        {
            await sender.SendJsonAsync(new { type = "axiom_ack", data = immediateAck }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task HandleExtensionWebSocketAsync(TcpClient tcp, NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (!req.Headers.TryGetValue("sec-websocket-key", out string? wsKey) || string.IsNullOrWhiteSpace(wsKey))
        {
            await HttpHelper.WriteResponseAsync(stream, 400, "Bad Request", "text/plain", "Missing Sec-WebSocket-Key"u8.ToArray(), null, ct).ConfigureAwait(false);
            tcp.Dispose();
            return;
        }

        string acceptKey = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey.Trim() + WebSocketGuid)));
        string handshake =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(15));
        using var sendLock = new SemaphoreSlim(1, 1);
        Guid sessionId = Guid.NewGuid();
        WebSocket? prevSocket;
        lock (_extSocketSync)
        {
            prevSocket = _activeExtSocket;
            _activeExtSocket = ws;
        }

        if (prevSocket != null)
        {
            try { prevSocket.Abort(); } catch { }
        }

        async Task SendExtJsonAsync(string json, CancellationToken sendCt)
        {
            if (ws.State != WebSocketState.Open) return;
            byte[] payload = Encoding.UTF8.GetBytes(json);
            await sendLock.WaitAsync(sendCt).ConfigureAwait(false);
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, sendCt).ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
        }

        _extBridge.SetSession(sessionId, SendExtJsonAsync);
        BroadcastEvent("axiom_state", _extBridge.GetState());
        Logger.Log($"RemoteServer: extension bridge connected ({sessionId:N})");

        try
        {
            await SendExtJsonAsync(JsonSerializer.Serialize(new { type = "ext_hello", ok = true }, HttpHelper.JsonOptions), ct).ConfigureAwait(false);

            var buffer = new byte[16 * 1024];
            var msgStream = new MemoryStream();

            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    if (ws.State == WebSocketState.CloseReceived)
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                if (msgStream.Length + result.Count > 128 * 1024)
                {
                    msgStream.SetLength(0);
                    continue;
                }

                msgStream.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage)
                    continue;

                string msgJson = Encoding.UTF8.GetString(msgStream.GetBuffer(), 0, (int)msgStream.Length);
                msgStream.SetLength(0);
                await ProcessExtensionMessageAsync(sessionId, msgJson, SendExtJsonAsync, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: extension bridge loop error: {ex.Message}");
        }
        finally
        {
            lock (_extSocketSync)
            {
                if (ReferenceEquals(_activeExtSocket, ws))
                    _activeExtSocket = null;
            }
            if (_extBridge.ClearSession(sessionId))
            {
                BroadcastEvent("axiom_state", _extBridge.GetState());
                Logger.Log($"RemoteServer: extension bridge disconnected ({sessionId:N})");
            }
            try { tcp.Dispose(); } catch { }
        }
    }

    private async Task ProcessExtensionMessageAsync(
        Guid sessionId,
        string msgJson,
        Func<string, CancellationToken, Task> sendJsonAsync,
        CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(msgJson);
            JsonElement root = doc.RootElement;
            string type = GetString(root, "type");

            switch (type)
            {
                case "ext_ping":
                    _extBridge.TouchHeartbeat(sessionId);
                    await sendJsonAsync("{\"type\":\"ext_pong\"}", ct).ConfigureAwait(false);
                    break;

                case "ext_state":
                {
                    AxiomBridgeStateDto updated = _extBridge.UpdateState(sessionId, root);
                    BroadcastEvent("axiom_state", updated);
                    break;
                }

                case "ext_ack":
                {
                    _extBridge.TouchHeartbeat(sessionId);
                    AxiomCommandAckDto ack = ExtensionBridgeController.ParseAck(root);
                    if (!string.IsNullOrEmpty(ack.CommandId) || !string.IsNullOrEmpty(ack.Message))
                        BroadcastEvent("axiom_ack", ack);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: ProcessExtensionMessage error: {ex.Message}");
        }
    }

    private void ShutdownExtensionSocket()
    {
        WebSocket? sock;
        lock (_extSocketSync)
        {
            sock = _activeExtSocket;
            _activeExtSocket = null;
        }
        _extBridge.Shutdown();
        if (sock != null)
        {
            try { sock.Abort(); } catch { }
        }
    }
}
