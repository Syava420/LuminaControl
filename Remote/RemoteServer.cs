using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LuminaControl.Remote.Rgb;

namespace LuminaControl.Remote;

public sealed record MonitorStateDto(string Id, string Name, bool IsInternal, int Brightness);

public sealed record RemoteStateDto(
    string ComputerName,
    bool Linked,
    IReadOnlyList<MonitorStateDto> Monitors,
    AudioState? Audio,
    SleepTimerState? Timer,
    NightModeState? Night,
    DisplayModeState? Display,
    string PowerProfile,
    AxiomBridgeStateDto? Axiom,
    bool IsElevated,
    RgbStateDto? Rgb,
    DropStateDto Drop,
    bool ChatOnly = false,
    string DeviceId = "",
    string DeviceName = "",
    AdbWifiStateDto? Adb = null
);

internal enum RemoteAuthScope
{
    None = 0,
    ChatOnly = 1,
    Full = 2
}

public sealed partial class RemoteServer : IDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private static readonly Dictionary<string, (string Suffix, string ContentType)> StaticAssets =
        new(StringComparer.Ordinal)
        {
            ["/style.css"] = ("web.style.css", "text/css; charset=utf-8"),
            ["/drop-chat.css"] = ("web.drop-chat.css", "text/css; charset=utf-8"),
            ["/app.js"] = ("web.app.js", "application/javascript; charset=utf-8"),
            ["/fullscreen.js"] = ("web.fullscreen.js", "application/javascript; charset=utf-8"),
            ["/axiom-pad.js"] = ("web.axiom-pad.js", "application/javascript; charset=utf-8"),
            ["/sites.js"] = ("web.sites.js", "application/javascript; charset=utf-8"),
            ["/touchpad.js"] = ("web.touchpad.js", "application/javascript; charset=utf-8"),
            ["/keyboard.js"] = ("web.keyboard.js", "application/javascript; charset=utf-8"),
            ["/settings.js"] = ("web.settings.js", "application/javascript; charset=utf-8"),
            ["/clipboard.js"] = ("web.clipboard.js", "application/javascript; charset=utf-8"),
            ["/adb.js"] = ("web.adb.js", "application/javascript; charset=utf-8"),
            ["/finder-settings.js"] = ("web.finder-settings.js", "application/javascript; charset=utf-8"),
            ["/devices.js"] = ("web.devices.js", "application/javascript; charset=utf-8"),
            ["/display.js"] = ("web.display.js", "application/javascript; charset=utf-8"),
            ["/rgb.js"] = ("web.rgb.js", "application/javascript; charset=utf-8"),
            ["/screen.js"] = ("web.screen.js", "application/javascript; charset=utf-8"),
            ["/screen-view.js"] = ("web.screen-view.js", "application/javascript; charset=utf-8"),
            ["/drop.js"] = ("web.drop.js", "application/javascript; charset=utf-8"),
            ["/drop-chat.js"] = ("web.drop-chat.js", "application/javascript; charset=utf-8"),
            ["/drop-audio.js"] = ("web.drop-audio.js", "application/javascript; charset=utf-8"),
            ["/drop-overlays.js"] = ("web.drop-overlays.js", "application/javascript; charset=utf-8"),
            ["/drop-connections.js"] = ("web.drop-connections.js", "application/javascript; charset=utf-8"),
            ["/wendy-bridge.css"] = ("web.wendy-bridge.css", "text/css; charset=utf-8"), // WendyDrop bridge
            ["/wendy-bridge.js"] = ("web.wendy-bridge.js", "application/javascript; charset=utf-8"), // WendyDrop bridge
            ["/wendy-actions.js"] = ("web.wendy-actions.js", "application/javascript; charset=utf-8"), // WendyDrop bridge
            ["/wendy/adapter.js"] = ("web.wendy.adapter.js", "application/javascript; charset=utf-8"), // WendyDrop bridge
            ["/wendy/render.js"] = ("web.wendy.render.js", "application/javascript; charset=utf-8"), // WendyDrop bridge
            ["/icon-192.png"] = ("web.icon-192.png", "image/png"),
            ["/icon-512.png"] = ("web.icon-512.png", "image/png"),
            ["/apple-touch-icon.png"] = ("web.apple-touch-icon.png", "image/png"),
            ["/rgb/styles.css"] = ("web.rgb.styles.css", "text/css; charset=utf-8"),
            ["/rgb/keyboard.css"] = ("web.rgb.keyboard.css", "text/css; charset=utf-8"),
            ["/rgb/js/api.js"] = ("web.rgb.js.api.js", "application/javascript; charset=utf-8"),
            ["/rgb/js/app.js"] = ("web.rgb.js.app.js", "application/javascript; charset=utf-8"),
            ["/rgb/js/color-picker.js"] = ("web.rgb.js.color-picker.js", "application/javascript; charset=utf-8"),
            ["/rgb/js/keyboard-map.js"] = ("web.rgb.js.keyboard-map.js", "application/javascript; charset=utf-8"),
            ["/rgb/js/keyboard-view.js"] = ("web.rgb.js.keyboard-view.js", "application/javascript; charset=utf-8"),
            ["/rgb/js/presets-ui.js"] = ("web.rgb.js.presets-ui.js", "application/javascript; charset=utf-8"),
            ["/rgb/js/toolbar.js"] = ("web.rgb.js.toolbar.js", "application/javascript; charset=utf-8")
        };

    private readonly AudioController _audio;
    private readonly PowerController _power;
    private readonly DisplayGammaController _gamma;
    private readonly RgbController _rgb;
    private readonly DropController _drop;
    private readonly AdbWifiController _adb;
    private readonly Func<IReadOnlyList<MonitorStateDto>> _getMonitors;
    private readonly Func<bool> _getLinked;
    private readonly Action<string, int> _setBrightness;
    private readonly Action _onRefreshMonitors;

    private readonly ConcurrentDictionary<Guid, WsClient> _clients = new();
    private readonly object _lifecycleSync = new();
    private readonly TextFocusMonitor _textFocusMonitor;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _skipIntroCts;
    private string _token = string.Empty;
    private string _chatToken = string.Empty;
    private long _lastBlockedNotifyTickMs;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public int ActualPort { get; private set; }
    public string? LastError { get; private set; }
    public int ConnectedClientCount => _clients.Count;
    public Action<string, string, string>? OnFinderRegister { get; set; }
    public Action<string>? OnClipboardFromPhone { get; set; }

    public event Action? StatusChanged;

    public RemoteServer(
        AudioController audio,
        PowerController power,
        DisplayGammaController gamma,
        RgbController rgb,
        DropController drop,
        AdbWifiController adb,
        Func<IReadOnlyList<MonitorStateDto>> getMonitors,
        Func<bool> getLinked,
        Action<string, int> setBrightness,
        Action onRefreshMonitors)
    {
        _audio = audio;
        _power = power;
        _gamma = gamma;
        _rgb = rgb;
        _drop = drop;
        _adb = adb;
        _getMonitors = getMonitors;
        _getLinked = getLinked;
        _setBrightness = setBrightness;
        _onRefreshMonitors = onRefreshMonitors;

        _audio.AudioChanged += state => BroadcastEvent("audio", state);
        _power.TimerChanged += state => BroadcastEvent("timer", state);
        _rgb.StateChanged += state => BroadcastEvent("rgb", state);
        _drop.DropChanged += state => BroadcastEvent("drop", state);
        _drop.ProgressChanged += progress => BroadcastEvent("drop_progress", progress);
        _adb.StateChanged += state => BroadcastEvent("adb", state);
        WendyBridge.StateChanged += () => BroadcastEvent("wendy_update", new { ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }); // WendyDrop bridge
        _textFocusMonitor = new TextFocusMonitor(
            () => !_clients.IsEmpty,
            (focused, byClick) => BroadcastEvent("text_focus", new { focused, byClick }));
    }

    public void UpdateToken(string token, string? chatToken = null)
    {
        _token = token;
        if (!string.IsNullOrEmpty(chatToken)) _chatToken = chatToken;
        foreach (var kv in _clients)
        {
            if (_clients.TryRemove(kv.Key, out var client))
            {
                _ = client.CloseAsync("Token rotated");
            }
        }
        StatusChanged?.Invoke();
    }

    public bool Start(int preferredPort, string token, string? chatToken = null)
    {
        lock (_lifecycleSync)
        {
            StopInternal();
            _token = token;
            _chatToken = chatToken ?? string.Empty;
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
                    _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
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

    public bool SendFindPhoneCommand(string cmd, string cmdId, int durationSec = 5, string? message = null, string? phone = null)
    {
        if (_clients.IsEmpty) return false;
        BroadcastEvent("find_phone", new
        {
            cmd,
            cmdId,
            durationSec,
            message = message ?? "",
            phone = phone ?? ""
        });
        return true;
    }

    public void BroadcastClipboard(string text)
    {
        if (_clients.IsEmpty || string.IsNullOrEmpty(text)) return;
        BroadcastEvent("clipboard_sync", new { text });
    }

    private void StopInternal()
    {
        IsRunning = false;
        ActualPort = 0;

        try { _cts?.Cancel(); } catch { }
        try { Interlocked.Exchange(ref _skipIntroCts, null)?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        ShutdownExtensionSocket();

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
                tcp.ReceiveBufferSize = 1024 * 1024;
                tcp.SendBufferSize = 1024 * 1024;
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
        string remoteIp = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? string.Empty;
        try
        {
            stream = tcp.GetStream();
            var req = await HttpHelper.ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
            if (req == null)
                return;

            if (req.IsWebSocketUpgrade && string.Equals(req.Path, "/ws", StringComparison.Ordinal))
            {
                RemoteAuthScope wsScope = ResolveAuthScope(req.Token);
                if (wsScope == RemoteAuthScope.None)
                {
                    await HttpHelper.WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }

                await HandleWebSocketAsync(tcp, stream, req, wsScope, ct).ConfigureAwait(false);
                handedOffToWebSocket = true;
                return;
            }

            if (req.IsWebSocketUpgrade && string.Equals(req.Path, "/ws-ext", StringComparison.Ordinal))
            {
                RemoteAuthScope extScope = ResolveAuthScope(req.Token);
                if (extScope == RemoteAuthScope.None)
                {
                    await HttpHelper.WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }
                if (extScope == RemoteAuthScope.ChatOnly)
                {
                    await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "application/json; charset=utf-8", "{\"error\":\"chat_only_token\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                    return;
                }

                await HandleExtensionWebSocketAsync(tcp, stream, req, ct).ConfigureAwait(false);
                handedOffToWebSocket = true;
                return;
            }

            if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(req.Path, "/api/drop/upload", StringComparison.Ordinal))
            {
                await TryHandleDropUploadAsync(stream, req, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(req.Path, "/api/wendy/upload", StringComparison.Ordinal)) // WendyDrop bridge
            {
                await TryHandleWendyUploadAsync(stream, req, remoteIp, ct).ConfigureAwait(false);
                return;
            }

            await RouteHttpRequestAsync(stream, req, remoteIp, ct).ConfigureAwait(false);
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

    private async Task RouteHttpRequestAsync(NetworkStream stream, ParsedHttpRequest req, string remoteIp, CancellationToken ct)
    {
        if (string.Equals(req.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
        {
            await HttpHelper.WriteResponseAsync(stream, 204, "No Content", "text/plain", [], null, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            if (StaticAssets.TryGetValue(req.Path, out var asset))
            {
                byte[] bytes = HttpHelper.ReadEmbeddedResource(asset.Suffix);
                await HttpHelper.WriteResponseAsync(stream, 200, "OK", asset.ContentType, bytes, null, ct).ConfigureAwait(false);
                return;
            }

            if (string.Equals(req.Path, "/favicon.ico", StringComparison.Ordinal))
            {
                await HttpHelper.WriteResponseAsync(stream, 204, "No Content", "image/x-icon", [], null, ct).ConfigureAwait(false);
                return;
            }
        }

        if (await TryHandleUnauthenticatedPublicRouteAsync(stream, req, remoteIp, ct).ConfigureAwait(false))
        {
            return;
        }

        RemoteAuthScope scope = ResolveAuthScope(req.Token);
        if (scope == RemoteAuthScope.None)
        {
            if (string.Equals(req.Path, "/", StringComparison.Ordinal) ||
                string.Equals(req.Path, "/index.html", StringComparison.Ordinal) ||
                string.Equals(req.Path, "/rgb", StringComparison.Ordinal) ||
                string.Equals(req.Path, "/rgb/", StringComparison.Ordinal))
            {
                bool wantsJson = req.Headers.TryGetValue("accept", out var accept) &&
                                 accept.Contains("application/json", StringComparison.OrdinalIgnoreCase);
                if (wantsJson)
                {
                    await HttpHelper.WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                }
                else
                {
                    byte[] authHtml = Encoding.UTF8.GetBytes(HttpHelper.BuildAuthGateHtml());
                    await HttpHelper.WriteResponseAsync(stream, 401, "Unauthorized", "text/html; charset=utf-8", authHtml, null, ct).ConfigureAwait(false);
                }
            }
            else
            {
                await HttpHelper.WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
            }
            return;
        }

        if (scope == RemoteAuthScope.ChatOnly && !IsChatAllowedRoute(req.Method, req.Path) && !IsWendyAllowed(scope, req.Path, remoteIp)) // WendyDrop bridge
        {
            await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "application/json; charset=utf-8", "{\"error\":\"chat_only_token\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(req.Path, "/", StringComparison.Ordinal) || string.Equals(req.Path, "/index.html", StringComparison.Ordinal)))
        {
            string matchedToken = scope == RemoteAuthScope.Full ? _token : _chatToken;
            string htmlText = Encoding.UTF8.GetString(HttpHelper.ReadEmbeddedResource("web.index.html"));
            string tokenizedManifestHref = $"href=\"/manifest.webmanifest?token={Uri.EscapeDataString(matchedToken)}\"";
            htmlText = htmlText.Replace("href=\"/manifest.webmanifest\"", tokenizedManifestHref, StringComparison.Ordinal);
            byte[] html = Encoding.UTF8.GetBytes(htmlText);
            string setCookie = $"lumina_token={matchedToken}; Path=/; SameSite=Lax";
            await HttpHelper.WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", html, setCookie, ct).ConfigureAwait(false);
            return;
        }

        if (await TryHandleRgbPageAsync(stream, req, ct).ConfigureAwait(false))
        {
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/manifest.webmanifest", StringComparison.Ordinal))
        {
            byte[] manifestBytes = BuildManifestJson();
            await HttpHelper.WriteResponseAsync(stream, 200, "OK", "application/manifest+json; charset=utf-8", manifestBytes, null, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/state", StringComparison.Ordinal))
        {
            if (scope == RemoteAuthScope.Full)
                _adb.NotifyClientIp(remoteIp, triggerAutoConnect: false);
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", BuildState(scope), ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/adb/status", StringComparison.Ordinal))
        {
            var adb = await _adb.RefreshStatusAsync(ct).ConfigureAwait(false);
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", adb, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/devices", StringComparison.Ordinal))
        {
            var devices = await BuildDevicesSnapshotAsync().ConfigureAwait(false);
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", devices, ct).ConfigureAwait(false);
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            await TryHandleRgbGetAsync(stream, req, ct).ConfigureAwait(false))
        {
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            await TryHandleExtensionGetAsync(stream, req, ct).ConfigureAwait(false))
        {
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            await TryHandleScreenGetAsync(stream, req, ct).ConfigureAwait(false))
        {
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            await TryHandleWendyGetAsync(stream, req, ct).ConfigureAwait(false)) // WendyDrop bridge
        {
            return;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            await TryHandleDropGetAsync(stream, req, scope, ct).ConfigureAwait(false))
        {
            return;
        }

        if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            using var doc = HttpHelper.ParseJsonBody(req.Body);
            if (doc == null)
            {
                await HttpHelper.WriteResponseAsync(stream, 400, "Bad Request", "application/json; charset=utf-8", "{\"error\":\"invalid_json\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                return;
            }

            if (await TryHandleWendyPostAsync(stream, req.Path, doc.RootElement, ct).ConfigureAwait(false)) // WendyDrop bridge
                return;

            if (await TryHandlePostRouteAsync(stream, req.Path, doc.RootElement, remoteIp, ct).ConfigureAwait(false))
                return;
        }

        await HttpHelper.WriteResponseAsync(stream, 404, "Not Found", "application/json; charset=utf-8", "{\"error\":\"not_found\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
    }

    private async Task<bool> TryHandlePostRouteAsync(NetworkStream stream, string path, JsonElement root, string remoteIp, CancellationToken ct)
    {
        switch (path)
        {
            case "/api/brightness":
            {
                string id = GetString(root, "id");
                int val = GetInt(root, "value", 50);
                _setBrightness(id, Math.Clamp(val, -60, 100));
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/display/night":
            {
                NightModeState current = _gamma.GetNightModeState();
                bool enabled = TryGetBool(root, "enabled", out bool en) ? en : !current.Enabled;
                int warmth = root.TryGetProperty("warmth", out _) ? GetInt(root, "warmth", current.Warmth) : current.Warmth;
                var night = _gamma.SetNightMode(enabled, warmth);
                BroadcastEvent("night", night);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, night }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/display/mode":
            {
                string mode = GetString(root, "mode");
                bool ok = DisplayTopologyController.SwitchMode(mode, () =>
                {
                    ScreenMirrorController.InvalidateDisplayCache();
                    _gamma.ReapplyAll();
                    _rgb.HandleDisplayTopologyChanged(DisplayTopologyController.GetDisplayModeState().Mode);
                    _onRefreshMonitors();
                    BroadcastScreenDisplays();
                });
                int code = ok ? 200 : 400;
                await HttpHelper.WriteJsonAsync(stream, code, ok ? "OK" : "Bad Request", new { ok, mode }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/power/profile":
            {
                string requested = GetString(root, "profile");
                var (ok, actual) = PowerPlanController.SetProfile(requested);
                BroadcastEvent("power_profile", new { profile = actual });
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok, profile = actual }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/media/skip-intro":
            {
                int seconds = GetInt(root, "seconds", 85);
                int stepSeconds = GetInt(root, "stepSeconds", 5);
                int presses = StartSkipIntro(seconds, stepSeconds);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, presses }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/audio/volume":
            {
                int val = GetInt(root, "value", 50);
                var audio = _audio.SetVolume(val);
                BroadcastEvent("audio", audio);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", audio, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/audio/mute":
            {
                AudioState audio = TryGetBool(root, "muted", out bool mutedVal)
                    ? _audio.SetMute(mutedVal)
                    : _audio.ToggleMute();
                BroadcastEvent("audio", audio);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", audio, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/audio/device":
            {
                string id = GetString(root, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { ok = false, message = "Не выбрано устройство." }, ct).ConfigureAwait(false);
                    return true;
                }
                bool ok = AudioDeviceSwitcher.SetDefaultOutputDevice(id);
                var audio = _audio.RefreshAndGetState();
                BroadcastEvent("audio", audio);
                var state = await BuildDevicesSnapshotAsync().ConfigureAwait(false);
                string msg = ok
                    ? (string.IsNullOrEmpty(audio.DeviceName) ? "Аудиовыход переключён" : audio.DeviceName)
                    : "Не удалось переключить аудиовыход.";
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok, message = msg, state }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/bluetooth/radio":
            {
                if (!TryGetBool(root, "enabled", out bool enable))
                {
                    await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { ok = false, message = "Не указано состояние enabled." }, ct).ConfigureAwait(false);
                    return true;
                }
                var res = await BluetoothController.SetRadioEnabledAsync(enable).ConfigureAwait(false);
                var audio = _audio.RefreshAndGetState();
                BroadcastEvent("audio", audio);
                var state = await BuildDevicesSnapshotAsync(res.State).ConfigureAwait(false);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = res.Ok, message = res.Message, state }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/bluetooth/device":
            {
                string address = GetString(root, "address");
                if (string.IsNullOrWhiteSpace(address) || !TryGetBool(root, "connect", out bool connect))
                {
                    await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { ok = false, message = "Не указаны параметры устройства." }, ct).ConfigureAwait(false);
                    return true;
                }
                var res = await BluetoothController.SetDeviceConnectedAsync(address, connect).ConfigureAwait(false);
                var audio = _audio.RefreshAndGetState();
                BroadcastEvent("audio", audio);
                var state = await BuildDevicesSnapshotAsync(res.State).ConfigureAwait(false);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = res.Ok, message = res.Message, state }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/input/key":
            {
                bool ok = SystemInputController.SendKey(GetString(root, "key"), out bool blocked);
                if (blocked) NotifyInputBlocked();
                int code = ok || blocked ? 200 : 400;
                string reason = code == 200 ? "OK" : "Bad Request";
                await HttpHelper.WriteJsonAsync(stream, code, reason, new { ok, blocked }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/input/text":
            {
                string text = GetString(root, "text");
                string mode = GetString(root, "mode", "type");
                bool pressEnter = GetBool(root, "pressEnter");
                bool ok = HandleTextCommand(text, mode, pressEnter, out bool blocked);
                if (blocked) NotifyInputBlocked();
                int code = ok || blocked ? 200 : 400;
                string reason = code == 200 ? "OK" : "Bad Request";
                await HttpHelper.WriteJsonAsync(stream, code, reason, new { ok, blocked }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/input/diff":
            {
                int erase = GetInt(root, "erase", 0);
                string text = GetString(root, "text");
                bool pressEnter = GetBool(root, "pressEnter");
                bool ok = SystemInputController.ApplyLiveDiff(erase, text, pressEnter);
                bool blocked = !ok;
                if (blocked) NotifyInputBlocked();
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok, blocked }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/input/mouse":
            {
                string kind = GetString(root, "kind");
                string btn = GetString(root, "button", "left");
                bool blocked = false;
                bool ok = kind switch
                {
                    "click" => SystemInputController.ClickMouse(btn, out blocked),
                    "down" => SystemInputController.MouseDown(btn, out blocked),
                    "up" => SystemInputController.MouseUp(btn, out blocked),
                    _ => false
                };
                if (blocked) NotifyInputBlocked();
                else if (kind == "click" && string.Equals(btn, "left", StringComparison.OrdinalIgnoreCase)) _textFocusMonitor.NotifyRemoteClick();
                int code = ok || blocked ? 200 : 400;
                string reason = code == 200 ? "OK" : "Bad Request";
                await HttpHelper.WriteJsonAsync(stream, code, reason, new { ok, blocked }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/power":
            {
                bool ok = HandlePowerCommand(GetString(root, "action"));
                await HttpHelper.WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/timer":
            {
                if (GetBool(root, "cancel"))
                {
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", _power.CancelTimer(), ct).ConfigureAwait(false);
                }
                else
                {
                    int mins = GetInt(root, "minutes", 30);
                    string action = GetString(root, "action", "sleep");
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", _power.StartTimer(mins, action), ct).ConfigureAwait(false);
                }
                return true;
            }
            default:
                if (await TryHandleRgbPostAsync(stream, path, root, ct).ConfigureAwait(false))
                    return true;
                if (await TryHandleExtensionPostAsync(stream, path, root, ct).ConfigureAwait(false))
                    return true;
                if (await TryHandleSystemPostAsync(stream, path, root, remoteIp, ct).ConfigureAwait(false))
                    return true;
                if (await TryHandleDropPostAsync(stream, path, root, ct).ConfigureAwait(false))
                    return true;
                return await TryHandleScreenPostAsync(stream, path, root, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleWebSocketAsync(TcpClient tcp, NetworkStream stream, ParsedHttpRequest req, RemoteAuthScope wsScope, CancellationToken ct)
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
        var clientId = Guid.NewGuid();
        bool isChatOnly = wsScope == RemoteAuthScope.ChatOnly;
        var client = new WsClient(ws, tcp, isChatOnly);
        _clients[clientId] = client;
        StatusChanged?.Invoke();

        if (!isChatOnly)
        {
            string? wsIp = (tcp.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString();
            _adb.NotifyClientIp(wsIp, triggerAutoConnect: true);
        }

        try
        {
            await client.SendJsonAsync(new { type = "state", data = BuildState(wsScope) }, ct).ConfigureAwait(false);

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
            string type = GetString(root, "type");
            if (sender.IsChatOnly && !string.Equals(type, "ping", StringComparison.Ordinal))
                return;

            switch (type)
            {
                case "ping":
                {
                    long ts = root.TryGetProperty("ts", out var tsEl) && tsEl.ValueKind == JsonValueKind.Number
                        ? tsEl.GetInt64()
                        : 0;
                    _ = sender.SendJsonAsync(new { type = "pong", ts }, CancellationToken.None);
                    break;
                }
                case "mouse_move":
                    if (!SystemInputController.MoveMouse(GetInt(root, "dx"), GetInt(root, "dy")))
                        NotifyInputBlocked();
                    else
                        NudgeActiveScreenStreams(false);
                    break;

                case "mouse_click":
                {
                    string clickBtn = GetString(root, "button", "left");
                    SystemInputController.ClickMouse(clickBtn, out bool blocked);
                    if (blocked) NotifyInputBlocked();
                    else
                    {
                        NudgeActiveScreenStreams();
                        if (string.Equals(clickBtn, "left", StringComparison.OrdinalIgnoreCase)) _textFocusMonitor.NotifyRemoteClick();
                    }
                    break;
                }

                case "mouse_at":
                {
                    int mon = GetInt(root, "monitor", 0);
                    double nx = GetDouble(root, "x", 0.5);
                    double ny = GetDouble(root, "y", 0.5);
                    string action = GetString(root, "action", "click");
                    SystemInputController.MoveOrActAtScreenNorm(mon, nx, ny, action, out bool blocked);
                    if (blocked) NotifyInputBlocked();
                    else
                    {
                        NudgeActiveScreenStreams();
                        if (action != "move") _textFocusMonitor.NotifyRemoteClick();
                    }
                    break;
                }

                case "screen_stream":
                    HandleScreenStreamCommand(sender, root);
                    break;

                case "mouse_down":
                {
                    string btn = GetString(root, "button", "left");
                    if (SystemInputController.MouseDown(btn, out bool blocked))
                        sender.TrackButtonDown(btn);
                    else if (blocked)
                        NotifyInputBlocked();
                    break;
                }
                case "mouse_up":
                {
                    string btn = GetString(root, "button", "left");
                    sender.TrackButtonUp(btn);
                    SystemInputController.MouseUp(btn, out bool blocked);
                    if (blocked) NotifyInputBlocked();
                    else NudgeActiveScreenStreams();
                    break;
                }
                case "mouse_scroll":
                    if (!SystemInputController.ScrollMouse(GetInt(root, "delta")))
                        NotifyInputBlocked();
                    else
                        NudgeActiveScreenStreams();
                    break;

                case "mouse_zoom":
                    if (!SystemInputController.ZoomMouse(GetInt(root, "delta")))
                        NotifyInputBlocked();
                    else
                        NudgeActiveScreenStreams();
                    break;

                case "brightness":
                    _setBrightness(GetString(root, "id"), Math.Clamp(GetInt(root, "value", 50), -60, 100));
                    break;

                case "night_mode":
                {
                    NightModeState current = _gamma.GetNightModeState();
                    bool enabled = TryGetBool(root, "enabled", out bool en) ? en : !current.Enabled;
                    int warmth = root.TryGetProperty("warmth", out _) ? GetInt(root, "warmth", current.Warmth) : current.Warmth;
                    var night = _gamma.SetNightMode(enabled, warmth);
                    BroadcastEvent("night", night);
                    break;
                }

                case "display_mode":
                    DisplayTopologyController.SwitchMode(GetString(root, "mode"), () =>
                    {
                        ScreenMirrorController.InvalidateDisplayCache();
                        _gamma.ReapplyAll();
                        _rgb.HandleDisplayTopologyChanged(DisplayTopologyController.GetDisplayModeState().Mode);
                        _onRefreshMonitors();
                        BroadcastScreenDisplays();
                    });
                    break;

                case "power_profile":
                {
                    var (_, actual) = PowerPlanController.SetProfile(GetString(root, "profile"));
                    BroadcastEvent("power_profile", new { profile = actual });
                    break;
                }

                case "skip_intro":
                    StartSkipIntro(GetInt(root, "seconds", 85), GetInt(root, "stepSeconds", 5));
                    break;

                case "volume":
                {
                    var audio = _audio.SetVolume(GetInt(root, "value", 50));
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
                    SystemInputController.SendKey(GetString(root, "key"), out bool blocked);
                    if (blocked) NotifyInputBlocked();
                    else NudgeActiveScreenStreams();
                    break;
                }

                case "text":
                {
                    HandleTextCommand(GetString(root, "text"), GetString(root, "mode", "type"), GetBool(root, "pressEnter"), out bool blocked);
                    if (blocked) NotifyInputBlocked();
                    else NudgeActiveScreenStreams();
                    break;
                }

                case "diff":
                    if (!SystemInputController.ApplyLiveDiff(GetInt(root, "erase"), GetString(root, "text"), GetBool(root, "pressEnter")))
                        NotifyInputBlocked();
                    else
                        NudgeActiveScreenStreams();
                    break;

                case "power":
                    HandlePowerCommand(GetString(root, "action"));
                    break;

                case "timer":
                    if (GetBool(root, "cancel"))
                        _power.CancelTimer();
                    else
                        _power.StartTimer(GetInt(root, "minutes", 30), GetString(root, "action", "sleep"));
                    break;

                case "axiom_command":
                    _ = HandlePhoneAxiomCommandAsync(sender, root);
                    break;

                case "rgb":
                    HandleWsRgbCommand(root);
                    break;

                case "reset_input":
                {
                    sender.ForceReleaseHeldButtons();
                    SystemInputController.ReleaseAllStuckInputs(out bool blocked);
                    if (blocked) NotifyInputBlocked();
                    break;
                }

                case "finder_register":
                {
                    OnFinderRegister?.Invoke(
                        GetString(root, "roomKey"),
                        GetString(root, "accessCode"),
                        GetString(root, "finderUrl")
                    );
                    break;
                }

                case "clipboard_sync":
                {
                    string clipText = GetString(root, "text");
                    if (!string.IsNullOrEmpty(clipText))
                        OnClipboardFromPhone?.Invoke(clipText);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: ProcessWsMessage error: {ex.Message}");
        }
    }

    private static bool HandleTextCommand(string text, string mode, bool pressEnter, out bool blocked)
    {
        blocked = false;
        switch (mode.ToLowerInvariant())
        {
            case "type":
                blocked = !SystemInputController.TypeText(text, pressEnter);
                return !blocked;
            case "clipboard":
                SystemInputController.SetClipboardText(text);
                return true;
            case "open_url":
                return SystemInputController.OpenUrl(text);
            default:
                return false;
        }
    }

    private byte[] BuildManifestJson()
    {
        var manifest = new
        {
            id = "/",
            name = "LuminaControl",
            short_name = "LuminaControl",
            description = "Пульт управления яркостью, звуком, тачпадом и ПК по Wi-Fi",
            start_url = $"/?token={Uri.EscapeDataString(_token)}",
            scope = "/",
            display = "standalone",
            orientation = "portrait",
            background_color = "#121214",
            theme_color = "#121214",
            lang = "ru",
            icons = new object[]
            {
                new { src = "/icon-192.png", sizes = "192x192", type = "image/png", purpose = "any" },
                new { src = "/icon-512.png", sizes = "512x512", type = "image/png", purpose = "any maskable" }
            }
        };
        return JsonSerializer.SerializeToUtf8Bytes(manifest);
    }

    private void NotifyInputBlocked()
    {
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastBlockedNotifyTickMs);
        if (now - prev < 3500) return;
        if (Interlocked.CompareExchange(ref _lastBlockedNotifyTickMs, now, prev) != prev) return;

        BroadcastEvent("input_blocked", new
        {
            message = "Окно защищено Windows (UAC или права администратора) — нажмите на обычное окно или запустите LuminaControl от админа"
        });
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

    private RemoteStateDto BuildState(RemoteAuthScope scope = RemoteAuthScope.Full)
    {
        if (scope == RemoteAuthScope.ChatOnly)
        {
            return new RemoteStateDto(
                Environment.MachineName,
                false,
                [],
                null,
                null,
                null,
                null,
                string.Empty,
                null,
                false,
                null,
                _drop.GetState(),
                ChatOnly: true,
                DeviceId: _deviceId,
                DeviceName: _deviceName
            );
        }

        return new RemoteStateDto(
            Environment.MachineName,
            _getLinked(),
            _getMonitors(),
            _audio.GetState(),
            _power.GetTimerState(),
            _gamma.GetNightModeState(),
            DisplayTopologyController.GetDisplayModeState(),
            PowerPlanController.GetProfile(),
            _extBridge.GetState(),
            StartupManager.IsElevated(),
            _rgb.GetStateSnapshot(),
            _drop.GetState(),
            ChatOnly: false,
            DeviceId: _deviceId,
            DeviceName: _deviceName,
            Adb: _adb.CurrentState
        );
    }

    private RemoteAuthScope ResolveAuthScope(string? candidate)
    {
        if (HttpHelper.IsTokenValid(_token, candidate)) return RemoteAuthScope.Full;
        if (HttpHelper.IsTokenValid(_chatToken, candidate)) return RemoteAuthScope.ChatOnly;
        return RemoteAuthScope.None;
    }

    private static bool IsChatAllowedRoute(string method, string path)
    {
        if (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            return path is "/" or "/index.html" or "/manifest.webmanifest" or "/api/state" or "/api/drop/state" or "/api/drop/qr"
                   || path.StartsWith("/api/drop/files/", StringComparison.Ordinal);
        }

        if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            return path is "/api/drop/upload" or "/api/drop/text" or "/api/drop/clipboard" or "/api/drop/open-url" or "/api/drop/delete" or "/api/drop/clear";
        }

        return false;
    }

    private int StartSkipIntro(int seconds, int stepSeconds)
    {
        int safeSeconds = Math.Clamp(seconds, 10, 300);
        int safeStep = Math.Clamp(stepSeconds, 5, 15);
        int presses = Math.Clamp((int)Math.Round(safeSeconds / (double)safeStep), 1, 60);

        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(_cts?.Token ?? CancellationToken.None);
        var prevCts = Interlocked.Exchange(ref _skipIntroCts, nextCts);
        try { prevCts?.Cancel(); } catch { }
        try { prevCts?.Dispose(); } catch { }

        CancellationToken ct = nextCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < presses; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    SystemInputController.SendKey("right", out bool blocked);
                    if (blocked)
                    {
                        NotifyInputBlocked();
                        break;
                    }
                    if (i + 1 < presses)
                        await Task.Delay(30, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"RemoteServer: StartSkipIntro error: {ex.Message}");
            }
        }, ct);

        return presses;
    }

    private async Task<object> BuildDevicesSnapshotAsync(BluetoothStateDto? knownBluetooth = null)
    {
        var (defaultId, defaultName, audioDevices) = AudioDeviceSwitcher.GetOutputDevices();
        var bluetooth = knownBluetooth ?? await BluetoothController.GetStateAsync().ConfigureAwait(false);
        return new
        {
            audio = new
            {
                defaultId,
                defaultName,
                devices = audioDevices
            },
            bluetooth,
            audioState = _audio.GetState()
        };
    }

    private void BroadcastEvent(string eventType, object data)
    {
        if (_clients.IsEmpty) return;
        bool allowedForChatOnly = eventType is "drop" or "drop_progress" or "wendy_update"; // WendyDrop bridge
        var payload = new { type = eventType, data };
        foreach (var kv in _clients)
        {
            if (kv.Value.IsChatOnly && !allowedForChatOnly)
                continue;
            _ = kv.Value.SendJsonAsync(payload, CancellationToken.None);
        }
    }

    private static bool RunTrue(Action act) { act(); return true; }
    private static string GetString(JsonElement el, string prop, string fallback = "") =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
    private static int GetInt(JsonElement el, string prop, int fallback = 0) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int num) ? num : fallback;
    private static bool GetBool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;

    private static bool TryGetBool(JsonElement el, string prop, out bool value)
    {
        if (el.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
        {
            value = v.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        try { _textFocusMonitor.Dispose(); } catch { }
        try { WendyBridge.Dispose(); } catch { } // WendyDrop bridge
        _captureGate.Dispose();
    }

    private sealed partial class WsClient(WebSocket socket, TcpClient tcp, bool isChatOnly = false) : IDisposable
    {
        public bool IsChatOnly { get; } = isChatOnly;
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly HashSet<string> _heldButtons = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _heldLock = new();
        private bool _disposed;

        public void TrackButtonDown(string button)
        {
            lock (_heldLock)
            {
                if (!_disposed) _heldButtons.Add(button);
            }
        }

        public void TrackButtonUp(string button)
        {
            lock (_heldLock)
            {
                _heldButtons.Remove(button);
            }
        }

        public void ForceReleaseHeldButtons() => ReleaseAllHeldButtons();

        private void ReleaseAllHeldButtons()
        {
            List<string> toRelease;
            lock (_heldLock)
            {
                if (_heldButtons.Count == 0) return;
                toRelease = [.. _heldButtons];
                _heldButtons.Clear();
            }

            foreach (string btn in toRelease)
            {
                SystemInputController.MouseUp(btn, out _);
            }
        }

        public Task SendJsonAsync(object payload, CancellationToken ct)
        {
            if (_disposed || socket.State != WebSocketState.Open) return Task.CompletedTask;
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, HttpHelper.JsonOptions);
            return SendBytesAsync(bytes, WebSocketMessageType.Text, ct);
        }

        private async Task SendBytesAsync(byte[] bytes, WebSocketMessageType messageType, CancellationToken ct)
        {
            if (_disposed || socket.State != WebSocketState.Open) return;

            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!_disposed && socket.State == WebSocketState.Open)
                {
                    await socket.SendAsync(new ArraySegment<byte>(bytes), messageType, true, ct).ConfigureAwait(false);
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
            StopScreenStream();
            ReleaseAllHeldButtons();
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
            StopScreenStream();
            ReleaseAllHeldButtons();
            if (_disposed) return;
            _disposed = true;
            try { socket.Dispose(); } catch { }
            try { tcp.Dispose(); } catch { }
            try { _sendLock.Dispose(); } catch { }
        }
    }
}
