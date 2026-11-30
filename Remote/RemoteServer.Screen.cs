using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class RemoteServer
{
    private readonly SemaphoreSlim _captureGate = new(1, 1);

    public void BroadcastScreenDisplays()
    {
        if (_clients.IsEmpty) return;
        var displays = ScreenMirrorController.GetActiveDisplays();
        BroadcastEvent("screen_displays", displays);
    }

    private async Task<bool> TryHandleScreenGetAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (string.Equals(req.Path, "/api/screen/displays", StringComparison.Ordinal))
        {
            var displays = ScreenMirrorController.GetActiveDisplays();
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { displays }, ct).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(req.Path, "/api/input/cursor", StringComparison.Ordinal))
        {
            bool ok = ScreenMirrorController.TryGetCursorPhysicalPosition(out int x, out int y);
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok, x, y }, ct).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(req.Path, "/api/screen/frame", StringComparison.Ordinal))
        {
            int monitor = ParseQueryInt(req.Query, "monitor", 0);
            int width = ParseQueryInt(req.Query, "width", 1440);
            int quality = ParseQueryInt(req.Query, "quality", 80);
            bool lossless = string.Equals(
                req.Query.TryGetValue("format", out string? fmt) ? fmt : null,
                "png",
                StringComparison.OrdinalIgnoreCase);

            ulong unusedSig = 0;
            ScreenCaptureFrame frame;
            await _captureGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                frame = await Task.Run(
                    () => ScreenMirrorController.CaptureFrame(monitor, width, quality, ref unusedSig, forceEncode: true, crop: null, preferLossless: lossless),
                    ct).ConfigureAwait(false);
            }
            finally
            {
                _captureGate.Release();
            }

            if (!string.IsNullOrEmpty(frame.Error) || frame.JpegBytes.Length == 0)
            {
                await HttpHelper.WriteJsonAsync(
                    stream,
                    503,
                    "Service Unavailable",
                    new { ok = false, error = frame.Error ?? "Не удалось захватить экран." },
                    ct).ConfigureAwait(false);
                return true;
            }

            await HttpHelper.WriteResponseAsync(stream, 200, "OK", frame.ContentType, frame.JpegBytes, null, ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task<bool> TryHandleScreenPostAsync(NetworkStream stream, string path, JsonElement root, CancellationToken ct)
    {
        if (!string.Equals(path, "/api/input/mouse-at", StringComparison.Ordinal))
            return false;

        int monitor = GetInt(root, "monitor", 0);
        double normX = GetDouble(root, "x", 0.5);
        double normY = GetDouble(root, "y", 0.5);
        string action = GetString(root, "action", "click");

        bool ok = SystemInputController.MoveOrActAtScreenNorm(monitor, normX, normY, action, out bool blocked);
        if (blocked) NotifyInputBlocked();
        else
        {
            NudgeActiveScreenStreams();
            if (action != "move") _textFocusMonitor.NotifyRemoteClick();
        }

        int code = ok || blocked ? 200 : 400;
        await HttpHelper.WriteJsonAsync(stream, code, code == 200 ? "OK" : "Bad Request", new { ok, blocked }, ct).ConfigureAwait(false);
        return true;
    }

    private void HandleScreenStreamCommand(WsClient client, JsonElement root)
    {
        bool enabled = GetBool(root, "enabled");
        int monitor = GetInt(root, "monitor", 0);
        int width = GetInt(root, "width", 1440);
        int quality = GetInt(root, "quality", 78);
        bool hd = !root.TryGetProperty("hd", out _) || GetBool(root, "hd");
        ScreenCropNorm? crop = ParseCropRect(root);

        if (!enabled)
        {
            client.StopScreenStream();
            return;
        }

        var displays = ScreenMirrorController.GetActiveDisplays();
        _ = client.SendJsonAsync(new { type = "screen_displays", data = displays }, CancellationToken.None);

        CancellationToken? startedToken = client.StartOrUpdateScreenStream(monitor, width, quality, hd, crop, out bool startedNewLoop);
        if (startedNewLoop && startedToken.HasValue)
        {
            CancellationToken loopCt = startedToken.Value;
            _ = Task.Run(() => RunClientScreenLoopAsync(client, loopCt), loopCt);
        }
        else
        {
            client.NudgeStream(forceKeyframe: true);
        }
    }

    private static ScreenCropNorm? ParseCropRect(JsonElement root)
    {
        if (!root.TryGetProperty("roi", out var roiEl) || roiEl.ValueKind != JsonValueKind.Object)
            return null;

        double x = GetDouble(roiEl, "x", 0.0);
        double y = GetDouble(roiEl, "y", 0.0);
        double w = GetDouble(roiEl, "w", 1.0);
        double h = GetDouble(roiEl, "h", 1.0);
        var crop = new ScreenCropNorm(x, y, w, h);
        return crop.IsCropped ? crop : null;
    }

    private async Task RunClientScreenLoopAsync(WsClient client, CancellationToken ct)
    {
        ulong lastSig = 0;
        int lastMonitor = -1;
        bool lastHd = true;
        ScreenCropNorm? lastCrop = null;
        long lastMotionAt = Environment.TickCount64;
        long lastErrorSentAt = 0;
        bool sentSharpStill = false;
        string? lastErrorText = null;

        try
        {
            while (!ct.IsCancellationRequested && client.IsOpen)
            {
                var (monitor, width, quality, hd, crop, forceRequested) = client.ConsumeStreamConfig();
                if (monitor != lastMonitor || hd != lastHd || !Nullable.Equals(crop, lastCrop))
                {
                    lastMonitor = monitor;
                    lastHd = hd;
                    lastCrop = crop;
                    lastSig = 0;
                    sentSharpStill = false;
                    forceRequested = true;
                }

                long now = Environment.TickCount64;
                int motionWidth = crop is { IsCropped: true } ? Math.Max(width, 1600) : width;

                ScreenCaptureFrame frame;
                await _captureGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    frame = ScreenMirrorController.CaptureFrame(
                        monitor, motionWidth, quality, ref lastSig, forceRequested, crop, preferLossless: false);
                }
                finally
                {
                    _captureGate.Release();
                }

                if (!string.IsNullOrEmpty(frame.Error))
                {
                    if (now - lastErrorSentAt >= 2500 || !string.Equals(frame.Error, lastErrorText, StringComparison.Ordinal))
                    {
                        lastErrorText = frame.Error;
                        lastErrorSentAt = now;
                        await client.SendJsonAsync(new { type = "screen_error", data = new { message = frame.Error } }, ct).ConfigureAwait(false);
                    }
                    await client.WaitStreamDelayOrNudgeAsync(600, ct).ConfigureAwait(false);
                    continue;
                }

                if (lastErrorText != null)
                {
                    lastErrorText = null;
                    await client.SendJsonAsync(new { type = "screen_error", data = new { message = string.Empty } }, ct).ConfigureAwait(false);
                }

                bool sentMotionFrame = !frame.Unchanged && frame.Packet.Length > 0;
                if (sentMotionFrame)
                {
                    lastMotionAt = now;
                    sentSharpStill = false;
                    await client.SendBinaryAsync(frame.Packet, ct).ConfigureAwait(false);
                }
                else if (hd && !sentSharpStill && now - lastMotionAt >= 180)
                {
                    // Screen settled: deliver one full-detail PNG (native 1:1 crop or up to 2560px) without updating motion signature.
                    ulong stillSig = 0;
                    ScreenCaptureFrame sharpFrame;
                    await _captureGate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        sharpFrame = ScreenMirrorController.CaptureFrame(
                            monitor, 2560, 94, ref stillSig, forceEncode: true, crop: crop, preferLossless: true);
                    }
                    finally
                    {
                        _captureGate.Release();
                    }

                    if (string.IsNullOrEmpty(sharpFrame.Error) && sharpFrame.Packet.Length > 0)
                    {
                        await client.SendBinaryAsync(sharpFrame.Packet, ct).ConfigureAwait(false);
                    }
                    sentSharpStill = true;
                }

                int nextDelay = sentMotionFrame ? 26 : (hd && !sentSharpStill ? 65 : 130);
                await client.WaitStreamDelayOrNudgeAsync(nextDelay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer: screen stream loop error: {ex.Message}");
        }
    }

    private void NudgeActiveScreenStreams(bool forceKeyframe = false)
    {
        foreach (var kv in _clients)
        {
            kv.Value.NudgeStream(forceKeyframe);
        }
    }

    private static double GetDouble(JsonElement el, string prop, double fallback = 0.0) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double num) ? num : fallback;

    private static int ParseQueryInt(Dictionary<string, string> query, string key, int fallback) =>
        query.TryGetValue(key, out string? raw) && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val)
            ? val
            : fallback;

    private sealed partial class WsClient
    {
        private readonly object _streamSync = new();
        private CancellationTokenSource? _streamCts;
        private SemaphoreSlim? _streamWakeSignal;
        private int _streamMonitor;
        private int _streamWidth = 1440;
        private int _streamQuality = 78;
        private bool _streamHd = true;
        private ScreenCropNorm? _streamCrop;
        private bool _streamForceRequested;

        public bool IsOpen => !_disposed && socket.State == WebSocketState.Open;

        public CancellationToken? StartOrUpdateScreenStream(
            int monitor, int width, int quality, bool hd, ScreenCropNorm? crop, out bool startedNewLoop)
        {
            lock (_streamSync)
            {
                _streamMonitor = Math.Max(0, monitor);
                _streamWidth = Math.Clamp(width, 480, 2560);
                _streamQuality = Math.Clamp(quality, 30, 96);
                _streamHd = hd;
                _streamCrop = crop;
                _streamForceRequested = true;

                if (_disposed)
                {
                    startedNewLoop = false;
                    return null;
                }

                if (_streamCts != null && !_streamCts.IsCancellationRequested)
                {
                    startedNewLoop = false;
                    ReleaseWakeUnsafe();
                    return null;
                }

                _streamCts?.Dispose();
                _streamWakeSignal?.Dispose();
                _streamCts = new CancellationTokenSource();
                _streamWakeSignal = new SemaphoreSlim(0, 1);
                startedNewLoop = true;
                return _streamCts.Token;
            }
        }

        public void StopScreenStream()
        {
            CancellationTokenSource? cts;
            SemaphoreSlim? sig;
            lock (_streamSync)
            {
                cts = _streamCts;
                sig = _streamWakeSignal;
                _streamCts = null;
                _streamWakeSignal = null;
                _streamCrop = null;
            }
            try { cts?.Cancel(); } catch { }
            try { cts?.Dispose(); } catch { }
            try { sig?.Dispose(); } catch { }
        }

        public (int Monitor, int Width, int Quality, bool Hd, ScreenCropNorm? Crop, bool ForceRequested) ConsumeStreamConfig()
        {
            lock (_streamSync)
            {
                bool force = _streamForceRequested;
                _streamForceRequested = false;
                return (_streamMonitor, _streamWidth, _streamQuality, _streamHd, _streamCrop, force);
            }
        }

        public void NudgeStream(bool forceKeyframe = false)
        {
            lock (_streamSync)
            {
                if (forceKeyframe) _streamForceRequested = true;
                ReleaseWakeUnsafe();
            }
        }

        public async Task WaitStreamDelayOrNudgeAsync(int delayMs, CancellationToken ct)
        {
            SemaphoreSlim? sig;
            lock (_streamSync)
            {
                sig = _streamWakeSignal;
            }
            if (sig == null)
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                return;
            }

            try
            {
                await sig.WaitAsync(delayMs, ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
        }

        public Task SendBinaryAsync(byte[] bytes, CancellationToken ct) =>
            SendBytesAsync(bytes, WebSocketMessageType.Binary, ct);

        private void ReleaseWakeUnsafe()
        {
            if (_streamWakeSignal != null && _streamWakeSignal.CurrentCount == 0)
            {
                try { _streamWakeSignal.Release(); } catch { }
            }
        }
    }
}
