using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed record MonitorStateDto(string Id, string Name, bool IsInternal, int Brightness);

public sealed record RemoteStateDto(
    string ComputerName,
    bool Linked,
    IReadOnlyList<MonitorStateDto> Monitors,
    AudioState Audio,
    SleepTimerState Timer
);

public sealed class RemoteServer : IDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly AudioController _audio;
    private readonly PowerController _power;
    private readonly Func<IReadOnlyList<MonitorStateDto>> _getMonitors;
    private readonly Func<bool> _getLinked;
    private readonly Action<string, int> _setBrightness;

    private readonly ConcurrentDictionary<Guid, WsClient> _clients = new();
    private readonly object _lifecycleSync = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private string _token = string.Empty;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public int ActualPort { get; private set; }
    public string? LastError { get; private set; }
    public int ConnectedClientCount => _clients.Count;

    public event Action? StatusChanged;

    public RemoteServer(
        AudioController audio,
        PowerController power,
        Func<IReadOnlyList<MonitorStateDto>> getMonitors,
        Func<bool> getLinked,
        Action<string, int> setBrightness)
    {
        _audio = audio;
        _power = power;
        _getMonitors = getMonitors;
        _getLinked = getLinked;
        _setBrightness = setBrightness;

        _audio.AudioChanged += state => BroadcastEvent("audio", state);
        _power.TimerChanged += state => BroadcastEvent("timer", state);
    }

    public void UpdateToken(string token)
    {
        _token = token;
        foreach (var kv in _clients)
        {
            if (_clients.TryRemove(kv.Key, out var client))
            {
                _ = client.CloseAsync("Token rotated");
            }
        }
        StatusChanged?.Invoke();
    }

    public bool Start(int preferredPort, string token)
    {
        lock (_lifecycleSync)
        {
            StopInternal();
            _token = token;
            LastError = null;

            Exception? lastBindEx = null;
            for (int offset = 0; offset <= 10; offset++)
            {
                int candidate = preferredPort + offset;
                if (candidate is < 1024 or > 65535) continue;

                TcpListener? listener = null;
                try
                {
                    listener = new TcpListener(IPAddress.Any, candidate);
                    listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    listener.Start(32);

                    _listener = listener;
                    ActualPort = candidate;
                    IsRunning = true;
                    _cts = new CancellationTokenSource();
                    _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
                    Logger.Log($"RemoteServer: listening on 0.0.0.0:{ActualPort}");
                    StatusChanged?.Invoke();
                    return true;
                }
                catch (Exception ex)
                {
                    lastBindEx = ex;
                    try { listener?.Stop(); } catch { }
                }
            }

            IsRunning = false;
            ActualPort = 0;
            LastError = $"Не удалось запустить сервер на порту {preferredPort}: {lastBindEx?.Message}";
            Logger.Log($"RemoteServer: {LastError}");
            StatusChanged?.Invoke();
            return false;
        }
    }

    public void Stop()
    {
        lock (_lifecycleSync)
        {
            StopInternal();
            StatusChanged?.Invoke();
        }
    }

    public void BroadcastBrightnessState()
    {
        BroadcastEvent("state", BuildState());
    }

    private void StopInternal()
    {
        IsRunning = false;
        ActualPort = 0;

        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        foreach (var kv in _clients)
        {
            if (_clients.TryRemove(kv.Key, out var client))
            {
                _ = client.CloseAsync("Server stopped");
            }
        }

        _cts?.Dispose();
        _cts = null;
        _listener = null;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                TcpClient tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                tcp.NoDelay = true;
                _ = Task.Run(() => HandleConnectionAsync(tcp, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.Log($"RemoteServer: accept error: {ex.Message}");
            }
        }
    }

    private async Task HandleConnectionAsync(TcpClient tcp, CancellationToken ct)
    {
        bool handedOffToWebSocket = false;
        NetworkStream? stream = null;
        try
        {
            stream = tcp.GetStream();
            var req = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
            if (req == null)
                return;

            if (req.IsWebSocketUpgrade && string.Equals(req.Path, "/ws", StringComparison.Ordinal))
            {
                if (!IsTokenValid(req.Token))
                {
                    await WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }

                await HandleWebSocketAsync(tcp, stream, req, ct).ConfigureAwait(false);
                handedOffToWebSocket = true;
                return;
            }

            await RouteHttpRequestAsync(stream, req, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: connection error: {ex.Message}");
        }
        finally
        {
            if (!handedOffToWebSocket)
            {
                try { stream?.Dispose(); } catch { }
                try { tcp.Dispose(); } catch { }
            }
        }
    }

    private async Task RouteHttpRequestAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (string.Equals(req.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            await WriteResponseAsync(stream, 204, "No Content", "text/plain", [], null, ct).ConfigureAwait(false);
            return;
        }

        // Public UI assets (contain no state or secrets)
        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(req.Path, "/style.css", StringComparison.Ordinal))
            {
                byte[] css = ReadEmbeddedResource("web.style.css");
                await WriteResponseAsync(stream, 200, "OK", "text/css; charset=utf-8", css, null, ct).ConfigureAwait(false);
                return;
            }
            if (string.Equals(req.Path, "/app.js", StringComparison.Ordinal))
            {
                byte[] js = ReadEmbeddedResource("web.app.js");
                await WriteResponseAsync(stream, 200, "OK", "application/javascript; charset=utf-8", js, null, ct).ConfigureAwait(false);
                return;
            }
            if (string.Equals(req.Path, "/favicon.ico", StringComparison.Ordinal))
            {
                await WriteResponseAsync(stream, 204, "No Content", "image/x-icon", [], null, ct).ConfigureAwait(false);
                return;
            }
        }

        // Protected routes require valid token
        if (!IsTokenValid(req.Token))
        {
            if (string.Equals(req.Path, "/", StringComparison.Ordinal) ||
                string.Equals(req.Path, "/index.html", StringComparison.Ordinal))
            {
                bool wantsJson = req.Headers.TryGetValue("accept", out var accept) &&
                                 accept.Contains("application/json", StringComparison.OrdinalIgnoreCase);
                if (wantsJson)
                {
                    await WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                }
                else
                {
                    byte[] authHtml = Encoding.UTF8.GetBytes(BuildAuthGateHtml());
                    await WriteResponseAsync(stream, 401, "Unauthorized", "text/html; charset=utf-8", authHtml, null, ct).ConfigureAwait(false);
                }
            }
            else
            {
                await WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
            }
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(req.Path, "/", StringComparison.Ordinal) || string.Equals(req.Path, "/index.html", StringComparison.Ordinal)))
        {
            byte[] html = ReadEmbeddedResource("web.index.html");
            string setCookie = $"lumina_token={_token}; Path=/; SameSite=Lax";
            await WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", html, setCookie, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/state", StringComparison.Ordinal))
        {
            await WriteJsonAsync(stream, 200, "OK", BuildState(), ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = ParseJsonBody(req.Body);
            if (doc == null)
            {
                await WriteResponseAsync(stream, 400, "Bad Request", "application/json; charset=utf-8", "{\"error\":\"invalid_json\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                return;
            }

            var root = doc.RootElement;
            switch (req.Path)
            {
                case "/api/brightness":
                {
                    string id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    int val = root.TryGetProperty("value", out var vEl) ? vEl.GetInt32() : 50;
                    _setBrightness(id, Math.Clamp(val, 0, 100));
                    await WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                    return;
                }
                case "/api/audio/volume":
                {
                    int val = root.TryGetProperty("value", out var vEl) ? vEl.GetInt32() : 50;
                    var audio = _audio.SetVolume(val);
                    BroadcastEvent("audio", audio);
                    await WriteJsonAsync(stream, 200, "OK", audio, ct).ConfigureAwait(false);
                    return;
                }
                case "/api/audio/mute":
                {
                    AudioState audio = root.TryGetProperty("muted", out var mEl) && (mEl.ValueKind == JsonValueKind.True || mEl.ValueKind == JsonValueKind.False)
                        ? _audio.SetMute(mEl.GetBoolean())
                        : _audio.ToggleMute();
                    BroadcastEvent("audio", audio);
                    await WriteJsonAsync(stream, 200, "OK", audio, ct).ConfigureAwait(false);
                    return;
                }
                case "/api/input/key":
                {
                    string key = root.TryGetProperty("key", out var kEl) ? kEl.GetString() ?? "" : "";
                    bool ok = SystemInputController.SendKey(key);
                    await WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                    return;
                }
                case "/api/input/text":
                {
                    string text = root.TryGetProperty("text", out var tEl) ? tEl.GetString() ?? "" : "";
                    string mode = root.TryGetProperty("mode", out var mEl) ? mEl.GetString() ?? "type" : "type";
                    bool pressEnter = root.TryGetProperty("pressEnter", out var eEl) && eEl.ValueKind == JsonValueKind.True;
                    bool ok = HandleTextCommand(text, mode, pressEnter);
                    await WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                    return;
                }
                case "/api/power":
                {
                    string action = root.TryGetProperty("action", out var aEl) ? aEl.GetString() ?? "" : "";
                    bool ok = HandlePowerCommand(action);
                    await WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                    return;
                }
                case "/api/timer":
                {
                    bool cancel = root.TryGetProperty("cancel", out var cEl) && cEl.ValueKind == JsonValueKind.True;
                    if (cancel)
                    {
                        var t = _power.CancelTimer();
                        await WriteJsonAsync(stream, 200, "OK", t, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        int mins = root.TryGetProperty("minutes", out var mEl) ? mEl.GetInt32() : 30;
                        string action = root.TryGetProperty("action", out var aEl) ? aEl.GetString() ?? "sleep" : "sleep";
                        var t = _power.StartTimer(mins, action);
                        await WriteJsonAsync(stream, 200, "OK", t, ct).ConfigureAwait(false);
                    }
                    return;
                }
            }
        }

        await WriteResponseAsync(stream, 404, "Not Found", "application/json; charset=utf-8", "{\"error\":\"not_found\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
    }

    private async Task HandleWebSocketAsync(TcpClient tcp, NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (!req.Headers.TryGetValue("sec-websocket-key", out string? wsKey) || string.IsNullOrWhiteSpace(wsKey))
        {
            await WriteResponseAsync(stream, 400, "Bad Request", "text/plain", "Missing Sec-WebSocket-Key"u8.ToArray(), null, ct).ConfigureAwait(false);
            tcp.Dispose();
            return;
        }

        string acceptKey = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey.Trim() + WebSocketGuid)));
        string handshake =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";

        byte[] handshakeBytes = Encoding.ASCII.GetBytes(handshake);
        await stream.WriteAsync(handshakeBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        using var ws = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.FromSeconds(20));
        var clientId = Guid.NewGuid();
        var client = new WsClient(ws, tcp);
        _clients[clientId] = client;
        StatusChanged?.Invoke();

        try
        {
            await client.SendJsonAsync(new { type = "state", data = BuildState() }, ct).ConfigureAwait(false);

            var buffer = new byte[16 * 1024];
            var msgStream = new MemoryStream();

            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await client.CloseAsync("Closed by client").ConfigureAwait(false);
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                    continue;

                if (msgStream.Length + result.Count > 256 * 1024)
                {
                    msgStream.SetLength(0);
                    continue;
                }

                msgStream.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    string msgJson = Encoding.UTF8.GetString(msgStream.GetBuffer(), 0, (int)msgStream.Length);
                    msgStream.SetLength(0);
                    ProcessWsMessage(client, msgJson);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (IOException) { }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: WebSocket loop error: {ex.Message}");
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            client.Dispose();
            StatusChanged?.Invoke();
        }
    }

    private void ProcessWsMessage(WsClient sender, string msgJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(msgJson);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var typeEl) ? typeEl.GetString() ?? "" : "";

            switch (type)
            {
                case "ping":
                    _ = sender.SendJsonAsync(new { type = "pong" }, CancellationToken.None);
                    break;

                case "mouse_move":
                {
                    int dx = root.TryGetProperty("dx", out var dxEl) ? dxEl.GetInt32() : 0;
                    int dy = root.TryGetProperty("dy", out var dyEl) ? dyEl.GetInt32() : 0;
                    SystemInputController.MoveMouse(dx, dy);
                    break;
                }

                case "mouse_click":
                {
                    string btn = root.TryGetProperty("button", out var bEl) ? bEl.GetString() ?? "left" : "left";
                    SystemInputController.ClickMouse(btn);
                    break;
                }

                case "mouse_scroll":
                {
                    int delta = root.TryGetProperty("delta", out var dEl) ? dEl.GetInt32() : 0;
                    SystemInputController.ScrollMouse(delta);
                    break;
                }

                case "brightness":
                {
                    string id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    int val = root.TryGetProperty("value", out var vEl) ? vEl.GetInt32() : 50;
                    _setBrightness(id, Math.Clamp(val, 0, 100));
                    break;
                }

                case "volume":
                {
                    int val = root.TryGetProperty("value", out var vEl) ? vEl.GetInt32() : 50;
                    var audio = _audio.SetVolume(val);
                    BroadcastEvent("audio", audio);
                    break;
                }

                case "mute":
                {
                    AudioState audio = root.TryGetProperty("muted", out var mEl) && (mEl.ValueKind == JsonValueKind.True || mEl.ValueKind == JsonValueKind.False)
                        ? _audio.SetMute(mEl.GetBoolean())
                        : _audio.ToggleMute();
                    BroadcastEvent("audio", audio);
                    break;
                }

                case "key":
                {
                    string key = root.TryGetProperty("key", out var kEl) ? kEl.GetString() ?? "" : "";
                    SystemInputController.SendKey(key);
                    break;
                }

                case "text":
                {
                    string text = root.TryGetProperty("text", out var tEl) ? tEl.GetString() ?? "" : "";
                    string mode = root.TryGetProperty("mode", out var mEl) ? mEl.GetString() ?? "type" : "type";
                    bool pressEnter = root.TryGetProperty("pressEnter", out var eEl) && eEl.ValueKind == JsonValueKind.True;
                    HandleTextCommand(text, mode, pressEnter);
                    break;
                }

                case "power":
                {
                    string action = root.TryGetProperty("action", out var aEl) ? aEl.GetString() ?? "" : "";
                    HandlePowerCommand(action);
                    break;
                }

                case "timer":
                {
                    bool cancel = root.TryGetProperty("cancel", out var cEl) && cEl.ValueKind == JsonValueKind.True;
                    if (cancel)
                        _power.CancelTimer();
                    else
                    {
                        int mins = root.TryGetProperty("minutes", out var mEl) ? mEl.GetInt32() : 30;
                        string action = root.TryGetProperty("action", out var aEl) ? aEl.GetString() ?? "sleep" : "sleep";
                        _power.StartTimer(mins, action);
                    }
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: ProcessWsMessage error: {ex.Message}");
        }
    }

    private static bool HandleTextCommand(string text, string mode, bool pressEnter)
    {
        switch (mode.ToLowerInvariant())
        {
            case "type":
                SystemInputController.TypeText(text, pressEnter);
                return true;
            case "clipboard":
                SystemInputController.SetClipboardText(text);
                return true;
            case "open_url":
                return SystemInputController.OpenUrl(text);
            default:
                return false;
        }
    }

    private static bool HandlePowerCommand(string action)
    {
        switch (action.ToLowerInvariant())
        {
            case "display_off":
                PowerController.TurnOffDisplays();
                return true;
            case "sleep":
                Task.Delay(150).ContinueWith(_ => PowerController.SleepPc());
                return true;
            case "restart":
                Task.Delay(150).ContinueWith(_ => PowerController.RestartPc());
                return true;
            case "shutdown":
                Task.Delay(150).ContinueWith(_ => PowerController.ShutdownPc());
                return true;
            default:
                return false;
        }
    }

    private RemoteStateDto BuildState()
    {
        return new RemoteStateDto(
            Environment.MachineName,
            _getLinked(),
            _getMonitors(),
            _audio.GetState(),
            _power.GetTimerState()
        );
    }

    private void BroadcastEvent(string eventType, object data)
    {
        if (_clients.IsEmpty) return;
        var payload = new { type = eventType, data };
        foreach (var kv in _clients)
        {
            _ = kv.Value.SendJsonAsync(payload, CancellationToken.None);
        }
    }

    private bool IsTokenValid(string? candidate)
    {
        if (string.IsNullOrEmpty(_token) || string.IsNullOrEmpty(candidate))
            return false;

        byte[] expected = Encoding.UTF8.GetBytes(_token);
        byte[] actual = Encoding.UTF8.GetBytes(candidate);
        if (expected.Length != actual.Length)
            return false;

        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static JsonDocument? ParseJsonBody(byte[] body)
    {
        if (body.Length == 0) return JsonDocument.Parse("{}");
        try
        {
            return JsonDocument.Parse(body);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ReadEmbeddedResource(string suffix)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? fullName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (fullName == null)
            return [];

        using Stream? s = asm.GetManifestResourceStream(fullName);
        if (s == null) return [];
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string BuildAuthGateHtml() => """
<!DOCTYPE html>
<html lang="ru">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
  <title>LuminaControl — Доступ</title>
  <style>
    :root { color-scheme: dark; }
    body {
      margin: 0; min-height: 100dvh; display: grid; place-items: center; padding: 20px;
      background: #121214; color: #F3F4F6;
      font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif;
    }
    .card {
      width: 100%; max-width: 380px; background: #1A1D21; border: 1px solid #2A2F35;
      border-radius: 16px; padding: 24px; box-sizing: border-box;
    }
    h1 { margin: 0 0 8px; font-size: 20px; }
    p { margin: 0 0 18px; color: #9CA3AF; font-size: 14px; line-height: 1.45; }
    input {
      width: 100%; box-sizing: border-box; min-height: 48px; padding: 12px 14px;
      border-radius: 12px; border: 1px solid #2A2F35; background: #121214; color: #F3F4F6;
      font-size: 15px; margin-bottom: 12px;
    }
    button {
      width: 100%; min-height: 48px; border: 0; border-radius: 12px;
      background: #6366F1; color: #fff; font-size: 15px; font-weight: 600; cursor: pointer;
    }
  </style>
</head>
<body>
  <form class="card" onsubmit="event.preventDefault(); const t=document.getElementById('tok').value.trim(); if(t){ localStorage.setItem('lumina_token', t); location.href='/?token='+encodeURIComponent(t); }">
    <h1>Нужен токен доступа</h1>
    <p>Отсканируй QR-код в программе LuminaControl на компьютере или введи секретный токен вручную.</p>
    <input id="tok" type="password" placeholder="Вставьте токен..." autocomplete="off" required>
    <button type="submit">Подключиться к ПК</button>
  </form>
  <script>
    const saved = localStorage.getItem('lumina_token');
    if (saved && !location.search.includes('token=')) {
      document.getElementById('tok').value = saved;
    }
  </script>
</body>
</html>
""";

    private static async Task WriteJsonAsync(NetworkStream stream, int code, string reason, object payload, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        await WriteResponseAsync(stream, code, reason, "application/json; charset=utf-8", bytes, null, ct).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        byte[] body,
        string? setCookie,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(setCookie))
            sb.Append($"Set-Cookie: {setCookie}\r\n");
        sb.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<ParsedHttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        using var headerMs = new MemoryStream();
        int headerEndIndex = -1;

        while (headerEndIndex < 0)
        {
            int read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read <= 0) return null;

            headerMs.Write(buffer, 0, read);
            if (headerMs.Length > 32 * 1024)
                return null;

            byte[] current = headerMs.GetBuffer();
            int len = (int)headerMs.Length;
            for (int i = 0; i <= len - 4; i++)
            {
                if (current[i] == '\r' && current[i + 1] == '\n' && current[i + 2] == '\r' && current[i + 3] == '\n')
                {
                    headerEndIndex = i + 4;
                    break;
                }
            }
        }

        byte[] allBytes = headerMs.ToArray();
        string headerText = Encoding.ASCII.GetString(allBytes, 0, headerEndIndex);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        string[] requestLine = lines[0].Split(' ', 3);
        if (requestLine.Length < 2) return null;

        string method = requestLine[0];
        string rawTarget = requestLine[1];
        string path = rawTarget;
        string? queryToken = null;

        int qIdx = rawTarget.IndexOf('?');
        if (qIdx >= 0)
        {
            path = rawTarget[..qIdx];
            string query = rawTarget[(qIdx + 1)..];
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && string.Equals(pair[..eq], "token", StringComparison.OrdinalIgnoreCase))
                {
                    queryToken = Uri.UnescapeDataString(pair[(eq + 1)..]);
                    break;
                }
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                string key = lines[i][..colon].Trim();
                string val = lines[i][(colon + 1)..].Trim();
                headers[key] = val;
            }
        }

        int contentLength = 0;
        if (headers.TryGetValue("content-length", out string? clStr))
        {
            int.TryParse(clStr, out contentLength);
            contentLength = Math.Clamp(contentLength, 0, 256 * 1024);
        }

        byte[] body = [];
        if (contentLength > 0)
        {
            body = new byte[contentLength];
            int alreadyRead = Math.Min(allBytes.Length - headerEndIndex, contentLength);
            if (alreadyRead > 0)
                Buffer.BlockCopy(allBytes, headerEndIndex, body, 0, alreadyRead);

            int offset = alreadyRead;
            while (offset < contentLength)
            {
                int r = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
                if (r <= 0) break;
                offset += r;
            }
        }

        string? token = queryToken;
        if (string.IsNullOrEmpty(token) && headers.TryGetValue("x-remote-token", out string? headerTok))
            token = headerTok;

        if (string.IsNullOrEmpty(token) && headers.TryGetValue("authorization", out string? auth) &&
            auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            token = auth["Bearer ".Length..].Trim();
        }

        if (string.IsNullOrEmpty(token) && headers.TryGetValue("cookie", out string? cookieHeader))
        {
            foreach (string cookie in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string c = cookie.Trim();
                if (c.StartsWith("lumina_token=", StringComparison.Ordinal))
                {
                    token = Uri.UnescapeDataString(c["lumina_token=".Length..]);
                    break;
                }
            }
        }

        bool isWs = headers.TryGetValue("upgrade", out string? upg) &&
                    string.Equals(upg, "websocket", StringComparison.OrdinalIgnoreCase);

        return new ParsedHttpRequest(method, path, token, headers, body, isWs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private sealed record ParsedHttpRequest(
        string Method,
        string Path,
        string? Token,
        Dictionary<string, string> Headers,
        byte[] Body,
        bool IsWebSocketUpgrade
    );

    private sealed class WsClient(WebSocket socket, TcpClient tcp) : IDisposable
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private bool _disposed;

        public async Task SendJsonAsync(object payload, CancellationToken ct)
        {
            if (_disposed || socket.State != WebSocketState.Open) return;

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_disposed && socket.State == WebSocketState.Open)
                {
                    await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
                }
            }
            catch { }
            finally
            {
                _sendLock.Release();
            }
        }

        public async Task CloseAsync(string reason)
        {
            if (_disposed) return;
            try
            {
                if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                {
                    using var cts = new CancellationTokenSource(500);
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, reason, cts.Token).ConfigureAwait(false);
                }
            }
            catch { }
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { socket.Dispose(); } catch { }
            try { tcp.Dispose(); } catch { }
            try { _sendLock.Dispose(); } catch { }
        }
    }
}
