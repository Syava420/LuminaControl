using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

/// <summary>
/// Built-in WendyDrop host endpoint for PC: answers UDP 45678 discovery beacons
/// and accepts incoming /ws, /upload, and /files requests from friends in LAN.
/// </summary>
internal sealed class WendyHostServer : IDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const string DiscoverPayload = "WENDYDROP_DISCOVER";

    private sealed record WsClientEntry(WebSocket Socket, string RoomKey);

    private readonly Func<string> _getNickname;
    private readonly Func<string> _getPin;
    private readonly Func<string, List<WendyPcBridge.WendyMsg>> _getHistory;
    private readonly Func<string, string?> _resolveDownloadPath;
    private readonly Action<string, string, string> _onPeerConnected;
    private readonly Action<string, string, string, long, string> _onIncomingText;
    private readonly Action<string, string, string, long, string, string> _onIncomingFile;
    private readonly string _downloadsDir;

    private readonly ConcurrentDictionary<Guid, WsClientEntry> _wsClients = new();
    private readonly ConcurrentDictionary<string, byte> _authorizedIps = new(StringComparer.Ordinal);
    private TcpListener? _listener;
    private UdpClient? _udpResponder;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public int Port { get; private set; }

    public WendyHostServer(
        string downloadsDir,
        Func<string> getNickname,
        Func<string> getPin,
        Func<string, List<WendyPcBridge.WendyMsg>> getHistory,
        Func<string, string?> resolveDownloadPath,
        Action<string, string, string> onPeerConnected,
        Action<string, string, string, long, string> onIncomingText,
        Action<string, string, string, long, string, string> onIncomingFile)
    {
        _downloadsDir = downloadsDir;
        _getNickname = getNickname;
        _getPin = getPin;
        _getHistory = getHistory;
        _resolveDownloadPath = resolveDownloadPath;
        _onPeerConnected = onPeerConnected;
        _onIncomingText = onIncomingText;
        _onIncomingFile = onIncomingFile;
    }

    public void Start()
    {
        if (_disposed || _listener != null) return;
        _cts = new CancellationTokenSource();

        for (int candidate = 48770; candidate <= 48790; candidate++)
        {
            TcpListener? tcp = null;
            try
            {
                tcp = new TcpListener(IPAddress.Any, candidate);
                tcp.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                tcp.Start(16);
                _listener = tcp;
                Port = candidate;
                _ = Task.Run(() => AcceptLoopAsync(tcp, _cts.Token));
                break;
            }
            catch
            {
                try { tcp?.Stop(); } catch { }
            }
        }

        _ = Task.Run(() => UdpResponderLoopAsync(_cts.Token));
    }

    public async Task BroadcastJsonAsync(object payload, string? targetRoomKey = null)
    {
        if (_wsClients.IsEmpty) return;
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        foreach (var kv in _wsClients)
        {
            if (kv.Value.Socket.State != WebSocketState.Open)
            {
                _wsClients.TryRemove(kv.Key, out _);
                continue;
            }
            if (!string.IsNullOrEmpty(targetRoomKey) &&
                !string.Equals(kv.Value.RoomKey, targetRoomKey, StringComparison.Ordinal))
            {
                continue;
            }
            try
            {
                await kv.Value.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                _wsClients.TryRemove(kv.Key, out _);
            }
        }
    }

    private async Task UdpResponderLoopAsync(CancellationToken ct)
    {
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.EnableBroadcast = true;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, WendyPcBridge.UdpPort));
            _udpResponder = udp;

            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (res.Buffer.Length == 0 || res.Buffer.Length > 256) continue;
                string txt = Encoding.UTF8.GetString(res.Buffer).Trim();
                if (!string.Equals(txt, DiscoverPayload, StringComparison.OrdinalIgnoreCase)) continue;

                string senderIp = res.RemoteEndPoint.Address.ToString();
                if (WendyPcBridge.IsOwnLanIp(senderIp)) continue;

                string lanIp = WendyPcBridge.GetPreferredLanIp();
                if (string.IsNullOrEmpty(lanIp) || Port <= 0) continue;

                string json = JsonSerializer.Serialize(new
                {
                    app = "WendyDrop",
                    ip = lanIp,
                    port = Port,
                    pin = _getPin(),
                    deviceName = _getNickname(),
                    deviceType = "windows"
                });
                byte[] reply = Encoding.UTF8.GetBytes(json);
                await udp.SendAsync(reply, res.RemoteEndPoint, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Log($"WendyHostServer: UDP responder stopped: {ex.Message}");
        }
    }

    private async Task AcceptLoopAsync(TcpListener tcp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                TcpClient client = await tcp.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        bool handedOff = false;
        NetworkStream? stream = null;
        string remoteIp = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        try
        {
            stream = tcp.GetStream();
            ParsedHttpRequest? req = await HttpHelper.ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
            if (req == null) return;

            if (req.IsWebSocketUpgrade && string.Equals(req.Path, "/ws", StringComparison.Ordinal))
            {
                string pin = req.Query.TryGetValue("pin", out string? p) ? p.Trim() : "";
                if (!string.Equals(pin, _getPin(), StringComparison.Ordinal))
                {
                    await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "text/plain; charset=utf-8", "invalid_pin"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }
                if (!string.IsNullOrEmpty(remoteIp)) _authorizedIps[remoteIp] = 1;
                string peerName = req.Query.TryGetValue("name", out string? nm) && !string.IsNullOrWhiteSpace(nm)
                    ? nm.Trim()
                    : $"WendyDrop ({remoteIp})";

                handedOff = true;
                await HandleWsAsync(tcp, stream, req, remoteIp, peerName, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(req.Path, "/upload", StringComparison.Ordinal))
            {
                if (!IsAuthorizedPeer(remoteIp, req))
                {
                    await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }
                await HandleUploadAsync(stream, req, remoteIp, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
                req.Path.StartsWith("/files/", StringComparison.Ordinal))
            {
                if (!IsAuthorizedPeer(remoteIp, req))
                {
                    await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "text/plain", "unauthorized"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }
                string rawName = Uri.UnescapeDataString(req.Path["/files/".Length..]).Trim('/');
                await HandleFileDownloadAsync(stream, rawName, ct).ConfigureAwait(false);
                return;
            }

            await HttpHelper.WriteResponseAsync(stream, 404, "Not Found", "text/plain", "not_found"u8.ToArray(), null, ct).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            if (!handedOff)
            {
                try { stream?.Dispose(); } catch { }
                try { tcp.Dispose(); } catch { }
            }
        }
    }

    private async Task HandleWsAsync(TcpClient tcp, NetworkStream stream, ParsedHttpRequest req, string remoteIp, string peerName, CancellationToken ct)
    {
        if (!req.Headers.TryGetValue("sec-websocket-key", out string? wsKey) || string.IsNullOrWhiteSpace(wsKey))
        {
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

        using WebSocket ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(15));
        Guid id = Guid.NewGuid();
        string peerRoomKey = WendyPcBridge.NormalizeRoomKey(remoteIp);
        _wsClients[id] = new WsClientEntry(ws, peerRoomKey);
        _onPeerConnected(remoteIp, peerName, _getPin());

        try
        {
            await BroadcastJsonAsync(new { type = "online_count", count = _wsClients.Count + 1 }).ConfigureAwait(false);
            var history = _getHistory(remoteIp);
            if (history.Count > 0)
            {
                byte[] histBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { type = "history_sync", messages = history }));
                await ws.SendAsync(histBytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }

            byte[] buf = new byte[64 * 1024];
            var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                WebSocketReceiveResult res = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close) break;
                ms.Write(buf, 0, res.Count);
                if (!res.EndOfMessage) continue;

                string txt = Encoding.UTF8.GetString(ms.ToArray());
                ms.SetLength(0);
                HandleIncomingWsText(txt, peerName, remoteIp, peerRoomKey);
            }
        }
        catch { }
        finally
        {
            _wsClients.TryRemove(id, out _);
            await BroadcastJsonAsync(new { type = "online_count", count = _wsClients.Count + 1 }).ConfigureAwait(false);
            try { tcp.Dispose(); } catch { }
        }
    }

    private void HandleIncomingWsText(string raw, string defaultPeerName, string remoteIp, string peerRoomKey)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var t) ? (t.GetString() ?? "").Trim().ToLowerInvariant() : "";
            if (type is "text" or "message" or "chat")
            {
                string id = root.TryGetProperty("id", out var iEl) ? (iEl.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(id)) id = Guid.NewGuid().ToString();
                string sender = root.TryGetProperty("sender", out var sEl) ? (sEl.GetString() ?? "") : defaultPeerName;
                string text = root.TryGetProperty("text", out var xEl) ? (xEl.GetString() ?? "") : "";
                long ts = root.TryGetProperty("timestamp", out var tsEl) && tsEl.TryGetInt64(out long tv) ? tv : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    _onIncomingText(id, sender, text, ts, remoteIp);
                    _ = BroadcastJsonAsync(new { type = "text", id, sender, text, timestamp = ts }, peerRoomKey);
                }
            }
        }
        catch { }
    }

    private async Task HandleUploadAsync(NetworkStream stream, ParsedHttpRequest req, string remoteIp, CancellationToken ct)
    {
        if (req.ContentLength < 0)
        {
            await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = "empty" }, ct).ConfigureAwait(false);
            return;
        }

        string safeName = WendyPcBridge.SanitizePublicFileName(
            req.Headers.TryGetValue("x-filename", out string? xf) ? Uri.UnescapeDataString(xf)
            : (req.Query.TryGetValue("filename", out string? qf) ? qf : "file.bin"));
        string sender = req.Headers.TryGetValue("x-sender", out string? xs) ? Uri.UnescapeDataString(xs) : "Друг";
        string msgId = req.Headers.TryGetValue("x-message-id", out string? xm) && !string.IsNullOrWhiteSpace(xm)
            ? xm
            : Guid.NewGuid().ToString();

        Directory.CreateDirectory(_downloadsDir);
        string dstPath = WendyPcBridge.AllocateUniquePath(_downloadsDir, safeName);
        string tmpPath = dstPath + ".part";
        string? contentType = req.Headers.TryGetValue("content-type", out string? ctHeader) ? ctHeader : null;
        await using var bounded = new PrefixedBoundedStream(req.InitialBodyBytes, stream, req.ContentLength, ct);

        try
        {
            long written;
            if (MultipartStreamReader.TryExtractBoundary(contentType, out string boundary))
            {
                (string mpTemp, string mpName, _, written) = await MultipartStreamReader.SaveFilePartAsync(
                    bounded,
                    boundary,
                    raw => (tmpPath, WendyPcBridge.SanitizePublicFileName(raw ?? "file.bin")),
                    (_, _) => { },
                    ct).ConfigureAwait(false);
                if (bounded.Remaining is > 0 and <= 8192)
                {
                    byte[] drainBuf = ArrayPool<byte>.Shared.Rent(4096);
                    try
                    {
                        while (bounded.Remaining > 0)
                        {
                            if (await bounded.ReadAsync(drainBuf.AsMemory(0, 4096), ct).ConfigureAwait(false) <= 0) break;
                        }
                    }
                    finally { ArrayPool<byte>.Shared.Return(drainBuf); }
                }
                if (!string.IsNullOrWhiteSpace(mpName)) safeName = mpName;
                dstPath = WendyPcBridge.AllocateUniquePath(_downloadsDir, safeName);
                File.Move(mpTemp, dstPath, overwrite: true);
            }
            else
            {
                await using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 512 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await bounded.CopyToAsync(fs, 512 * 1024, ct).ConfigureAwait(false);
                }
                written = new FileInfo(tmpPath).Length;
                File.Move(tmpPath, dstPath, overwrite: true);
            }

            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string finalName = Path.GetFileName(dstPath);
            string url = $"/files/{Uri.EscapeDataString(finalName)}";
            string peerRoomKey = WendyPcBridge.NormalizeRoomKey(remoteIp);
            _onIncomingFile(msgId, sender, finalName, written, dstPath, remoteIp);
            await BroadcastJsonAsync(new { type = "file", id = msgId, sender, filename = finalName, size = written, url, timestamp = ts }, peerRoomKey).ConfigureAwait(false);
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, id = msgId, filename = finalName, size = written, url }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            await HttpHelper.WriteJsonAsync(stream, 500, "Internal Server Error", new { error = ex.Message }, ct).ConfigureAwait(false);
        }
    }

    private bool IsAuthorizedPeer(string remoteIp, ParsedHttpRequest req)
    {
        if (IPAddress.TryParse(remoteIp, out var ip) && IPAddress.IsLoopback(ip))
            return true;
        if (!string.IsNullOrEmpty(remoteIp) && _authorizedIps.ContainsKey(remoteIp))
            return true;
        if (req.Query.TryGetValue("pin", out string? qp) && string.Equals(qp.Trim(), _getPin(), StringComparison.Ordinal))
            return true;
        if (req.Headers.TryGetValue("x-wendy-pin", out string? hp) && string.Equals(hp.Trim(), _getPin(), StringComparison.Ordinal))
            return true;
        return false;
    }

    private async Task HandleFileDownloadAsync(NetworkStream stream, string fileName, CancellationToken ct)
    {
        string clean = WendyPcBridge.SanitizePublicFileName(fileName);
        string? fullPath = _resolveDownloadPath(clean);
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
        {
            string candidate = Path.Combine(_downloadsDir, clean);
            if (File.Exists(candidate)) fullPath = candidate;
        }
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
        {
            await HttpHelper.WriteResponseAsync(stream, 404, "Not Found", "text/plain", "not_found"u8.ToArray(), null, ct).ConfigureAwait(false);
            return;
        }

        const int streamChunkSize = 512 * 1024;
        await using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, streamChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        string headers =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: application/octet-stream\r\n" +
            $"Content-Length: {fs.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), ct).ConfigureAwait(false);

        byte[] buffer = ArrayPool<byte>.Shared.Rent(streamChunkSize);
        try
        {
            int read;
            while ((read = await fs.ReadAsync(buffer.AsMemory(0, streamChunkSize), ct).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _udpResponder?.Dispose(); } catch { }
        foreach (var kv in _wsClients)
        {
            try { kv.Value.Socket.Dispose(); } catch { }
        }
        _wsClients.Clear();
    }
}
