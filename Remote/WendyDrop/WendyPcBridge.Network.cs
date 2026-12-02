using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class WendyPcBridge
{
    public void TouchDiscovery()
    {
        _discoveryExpiresTickMs = Environment.TickCount64 + 14_000;
        if (_udpCts == null)
        {
            StartUdpScanner();
        }
        else
        {
            _ = SendUdpProbeAsync();
        }
    }

    public void StopDiscovery()
    {
        try { _udpCts?.Cancel(); } catch { }
        try { _udpClient?.Dispose(); } catch { }
        _udpCts = null;
        _udpClient = null;
    }

    private void StartUdpScanner()
    {
        _udpCts = new CancellationTokenSource();
        var ct = _udpCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                _udpClient = new UdpClient(0) { EnableBroadcast = true };

                long lastProbe = 0;
                while (!ct.IsCancellationRequested && Environment.TickCount64 < _discoveryExpiresTickMs)
                {
                    long nowTick = Environment.TickCount64;
                    if (nowTick - lastProbe >= 1500)
                    {
                        lastProbe = nowTick;
                        await SendUdpProbeAsync().ConfigureAwait(false);
                        if (PruneExpiredPeers(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())) NotifyChanged();
                    }

                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(700);
                    try
                    {
                        var res = await _udpClient.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                        string raw = Encoding.UTF8.GetString(res.Buffer).Trim();
                        if (raw.StartsWith("{")) ParseUdpBeacon(raw, res.RemoteEndPoint.Address.ToString());
                    }
                    catch (OperationCanceledException) { }
                    catch { }
                }
            }
            catch { }
            finally
            {
                StopDiscovery();
            }
        }, ct);
    }

    private async Task SendUdpProbeAsync()
    {
        var udp = _udpClient;
        if (udp == null) return;
        byte[] probe = Encoding.UTF8.GetBytes(DiscoverPayload);
        foreach (var addr in GetBroadcastTargets())
        {
            try { await udp.SendAsync(probe, new IPEndPoint(addr, UdpPort)).ConfigureAwait(false); } catch { }
        }
    }

    private void ParseUdpBeacon(string rawJson, string fallbackIp)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            string app = root.TryGetProperty("app", out var a) ? a.GetString() ?? "" : "";
            if (!string.Equals(app, "WendyDrop", StringComparison.OrdinalIgnoreCase)) return;

            string ip = root.TryGetProperty("ip", out var ipEl) ? (ipEl.GetString() ?? "").Trim() : "";
            if (string.IsNullOrEmpty(ip)) ip = fallbackIp;
            if (!IPAddress.TryParse(ip, out var parsedIp) || IPAddress.IsLoopback(parsedIp)) return;
            if (IsOwnLanIp(ip)) return;

            int port = root.TryGetProperty("port", out var pEl) && pEl.TryGetInt32(out int pVal) ? pVal : 8080;
            if (port is <= 0 or > 65535) return;
            string pin = root.TryGetProperty("pin", out var pinEl) ? (pinEl.GetString() ?? "").Trim() : "";
            string type = root.TryGetProperty("deviceType", out var tEl) ? (tEl.GetString() ?? "windows").Trim() : "windows";
            string name = root.TryGetProperty("deviceName", out var nEl) ? (nEl.GetString() ?? "").Trim() : "";
            if (string.IsNullOrEmpty(name) && root.TryGetProperty("name", out var n2)) name = (n2.GetString() ?? "").Trim();
            if (string.IsNullOrEmpty(name)) name = $"WendyDrop ({ip})";

            var dto = new WendyPeerDto(ip, port, pin, name, type, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _peers[$"{ip}:{port}"] = dto;
            NotifyChanged();
        }
        catch { }
    }

    private async Task<bool> ProbeWsPinAsync(string ip, int port, string pin)
    {
        try
        {
            using var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(2200));
            string url = $"ws://{ip}:{port}/ws?pin={Uri.EscapeDataString(pin)}&name={Uri.EscapeDataString(_nickname)}";
            await ws.ConnectAsync(new Uri(url), cts.Token).ConfigureAwait(false);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "probe", CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ConnectWsLoopAsync(int generation)
    {
        var cts = new CancellationTokenSource();
        _wsCts = cts;
        var ct = cts.Token;
        bool wasConnected = false;
        string lastConnectErr = "";

        try
        {
            var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
            _ws = ws;
            string wsUrl = $"ws://{_targetIp}:{_targetPort}/ws?pin={Uri.EscapeDataString(_targetPin)}&name={Uri.EscapeDataString(_nickname)}";
            using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connectCts.CancelAfter(TimeSpan.FromSeconds(5));
                await ws.ConnectAsync(new Uri(wsUrl), connectCts.Token).ConfigureAwait(false);
            }

            if (generation != Volatile.Read(ref _connectGeneration) || ct.IsCancellationRequested)
                return;

            wasConnected = true;
            _reconnectAttempt = 0;
            _status = "connected";
            _error = "";
            _onlineCount = 2;
            await SendWsJsonAsync(new { type = "hello", deviceName = _nickname, deviceType = "windows" }).ConfigureAwait(false);
            await FlushPendingTextsAsync().ConfigureAwait(false);
            NotifyChanged();

            byte[] buf = new byte[64 * 1024];
            var ms = new MemoryStream();
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested && generation == Volatile.Read(ref _connectGeneration))
            {
                var res = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close)
                {
                    if (!string.IsNullOrWhiteSpace(res.CloseStatusDescription))
                        lastConnectErr = res.CloseStatusDescription;
                    break;
                }
                ms.Write(buf, 0, res.Count);
                if (res.EndOfMessage)
                {
                    string txt = Encoding.UTF8.GetString(ms.ToArray());
                    ms.SetLength(0);
                    HandleWsIncoming(txt);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_manualDisconnect && !ct.IsCancellationRequested && generation == Volatile.Read(ref _connectGeneration))
            {
                Logger.Log($"WendyPcBridge: WS connect/loop error ({_targetIp}:{_targetPort}): {ex.Message}");
                if (ex.Message.Contains("403") || ex.Message.Contains("401"))
                {
                    _status = "error";
                    _error = "Неверный PIN-код или доступ отклонен устройством";
                    NotifyChanged();
                    return;
                }
                lastConnectErr = ex is OperationCanceledException
                    ? $"Таймаут подключения к {_targetIp}:{_targetPort}"
                    : ex.Message;
            }
        }

        if (!_manualDisconnect && !string.IsNullOrEmpty(_targetIp) && !ct.IsCancellationRequested && generation == Volatile.Read(ref _connectGeneration))
        {
            int maxAttempts = wasConnected ? 6 : 3;
            int attempt = Interlocked.Increment(ref _reconnectAttempt);
            if (attempt <= maxAttempts)
            {
                _status = "reconnecting";
                _error = "";
                NotifyChanged();
                try
                {
                    await Task.Delay(Math.Min(3000, 600 * attempt), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (!_manualDisconnect && !string.IsNullOrEmpty(_targetIp) && !ct.IsCancellationRequested && generation == Volatile.Read(ref _connectGeneration))
                    _ = ConnectWsLoopAsync(generation);
            }
            else
            {
                _status = "error";
                _error = string.IsNullOrWhiteSpace(lastConnectErr)
                    ? $"Не удалось подключиться к {_targetIp}:{_targetPort}"
                    : $"Нет связи с {_targetIp}:{_targetPort} ({lastConnectErr})";
                NotifyChanged();
            }
        }
    }

    private async Task FlushPendingTextsAsync()
    {
        List<WendyMsg> copy;
        lock (_sync)
        {
            if (_pendingTexts.Count == 0) return;
            copy = _pendingTexts.ToList();
            _pendingTexts.Clear();
        }
        foreach (var m in copy)
        {
            await SendWsJsonAsync(new { type = "text", id = m.id, sender = _nickname, text = m.text, timestamp = m.timestamp }).ConfigureAwait(false);
            m.status = "done";
            UpsertAndSave(m);
        }
    }

    private async Task SendWsJsonAsync(object payload)
    {
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open) return;
        await _wsSendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ws.State != WebSocketState.Open) return;
            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
        }
        catch { }
        finally
        {
            _wsSendLock.Release();
        }
    }

    private void HandleWsIncoming(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string mtype = (root.TryGetProperty("type", out var tEl) ? tEl.GetString() : "")?.Trim().ToLowerInvariant() ?? "";
            if (mtype == "online_count")
            {
                _onlineCount = Math.Max(1, root.TryGetProperty("count", out var cEl) && cEl.TryGetInt32(out int c) ? c : 2);
                NotifyChanged();
                return;
            }
            if (mtype == "history_sync" && root.TryGetProperty("messages", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                lock (_sync)
                {
                    foreach (var el in arr.EnumerateArray())
                    {
                        var parsed = ParseWireMsg(el);
                        if (parsed != null) UpsertMessageLocked(parsed);
                    }
                    PersistLocked();
                }
                NotifyChanged();
                return;
            }
            if (mtype is "text" or "message" or "chat" or "chat_message" or "file")
            {
                var parsed = ParseWireMsg(root);
                if (parsed != null)
                {
                    bool added = UpsertAndSave(parsed);
                    NotifyChanged();
                    if (added && !parsed.isMine)
                    {
                        string body = parsed.type == "file" ? $"Файл: {parsed.filename}" : parsed.text;
                        IncomingNotification?.Invoke($"WendyDrop · {parsed.sender}", body);
                    }
                }
            }
        }
        catch { }
    }

    private void CloseWsOnly()
    {
        try { _wsCts?.Cancel(); } catch { }
        try { _ws?.Dispose(); } catch { }
        _ws = null;
        _wsCts = null;
    }

    private static List<IPAddress> GetBroadcastTargets()
    {
        var list = new HashSet<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (RemoteSettings.IsVirtualOrVpnAdapter(ni)) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] ipBytes = ua.Address.GetAddressBytes();
                    if (ipBytes[0] == 100 && ipBytes[1] >= 64 && ipBytes[1] <= 127) continue;
                    byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                    byte[] bcast = new byte[4];
                    for (int i = 0; i < 4; i++) bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                    list.Add(new IPAddress(bcast));
                }
            }
        }
        catch { }
        return list.ToList();
    }

    public static string GetPreferredLanIp()
    {
        var adapters = RemoteSettings.GetLanAdapters();
        return adapters.FirstOrDefault()?.IpAddress ?? "";
    }

    public static bool IsOwnLanIp(string ip)
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork && string.Equals(ua.Address.ToString(), ip, StringComparison.Ordinal))
                    return true;
            }
        }
        catch { }
        return false;
    }
}
