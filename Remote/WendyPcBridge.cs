using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

/// <summary>
/// Isolated PC client bridge for WendyDrop compatibility (UDP 45678, WS /ws, /upload, /files).
/// Uninstall: remove Remote/WendyPcBridge.cs, Remote/RemoteServer.Wendy.cs and // WendyDrop bridge lines.
/// </summary>
public sealed class WendyPcBridge : IDisposable
{
    public const int UdpPort = 45678;
    private const string DiscoverPayload = "WENDYDROP_DISCOVER";

    public sealed class WendyMsg
    {
        public string id { get; set; } = "";
        public string sender { get; set; } = "";
        public string type { get; set; } = "text";
        public string text { get; set; } = "";
        public string filename { get; set; } = "";
        public long size { get; set; }
        public string url { get; set; } = "";
        public string mimeType { get; set; } = "";
        public long timestamp { get; set; }
        public bool isMine { get; set; }
        public string status { get; set; } = "done"; // done | sending | uploading | downloading | error
        public string stageText { get; set; } = "";
        public int progress { get; set; } = 100;
        public long loadedBytes { get; set; }
        public bool downloaded { get; set; }
        public string localPath { get; set; } = "";
    }

    public sealed record WendyPeerDto(string ip, int port, string pin, string name, string deviceType, long lastSeenMs);

    private readonly string _storageDir;
    private readonly string _downloadsDir;
    private readonly string _nickFile;
    private readonly string _pinFile;
    private readonly string _soundFile;
    private volatile bool _soundEnabled = true;
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, WendyPeerDto> _peers = new();
    private readonly List<WendyMsg> _messages = new();
    private readonly List<WendyMsg> _pendingTexts = new();
    private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly WendyHostServer _hostServer;
    private string _myPin;
    private bool _isHostingRoom;

    private UdpClient? _udpClient;
    private CancellationTokenSource? _udpCts;
    private long _discoveryExpiresTickMs;

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _wsCts;
    private readonly SemaphoreSlim _wsSendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTransfers = new();
    private volatile bool _batchCancelRequested;
    private int _connectGeneration;
    private string _targetIp = "";
    private int _targetPort;
    private string _targetPin = "";
    private string _targetName = "";
    private string _roomKey = "";
    private bool _manualDisconnect = true;
    private int _reconnectAttempt;
    private string _status = "idle"; // idle | connecting | connected | reconnecting | error
    private string _error = "";
    private int _onlineCount = 1;
    private string _nickname;
    private bool _disposed;

    public event Action? StateChanged;
    public event Action<string, string>? IncomingNotification;

    public bool IsRoomActive => !string.IsNullOrEmpty(_targetIp) && _status is "connecting" or "connected" or "reconnecting";
    public bool SoundEnabled => _soundEnabled;

    public WendyPcBridge()
    {
        string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuminaControl", "wendydrop");
        Directory.CreateDirectory(appData);
        _storageDir = appData;
        _nickFile = Path.Combine(appData, "nick.txt");
        _pinFile = Path.Combine(appData, "pin.txt");
        _soundFile = Path.Combine(appData, "sound.txt");

        if (File.Exists(_soundFile))
        {
            string s = File.ReadAllText(_soundFile, Encoding.UTF8).Trim();
            _soundEnabled = !string.Equals(s, "0", StringComparison.Ordinal) && !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase);
        }

        string userDownloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "WendyDrop");
        Directory.CreateDirectory(userDownloads);
        _downloadsDir = userDownloads;
        CleanupTempLeftovers();

        _nickname = File.Exists(_nickFile) ? File.ReadAllText(_nickFile, Encoding.UTF8).Trim() : "";
        if (string.IsNullOrWhiteSpace(_nickname)) _nickname = Environment.MachineName;

        _myPin = File.Exists(_pinFile) ? File.ReadAllText(_pinFile, Encoding.UTF8).Trim() : "";
        if (!Regex.IsMatch(_myPin, @"^\d{5}$"))
        {
            _myPin = Random.Shared.Next(10000, 100000).ToString();
            try { File.WriteAllText(_pinFile, _myPin, Encoding.UTF8); } catch { }
        }

        _hostServer = new WendyHostServer(
            _downloadsDir,
            () => _nickname,
            () => _myPin,
            GetHostHistoryCopy,
            ResolveLocalFilePath,
            OnHostPeerConnected,
            OnHostIncomingText,
            OnHostIncomingFile);
        _hostServer.Start();
    }

    private List<WendyMsg> GetHostHistoryCopy()
    {
        lock (_sync) return _messages.Select(CloneMsg).ToList();
    }

    private string? ResolveLocalFilePath(string safeName)
    {
        lock (_sync)
        {
            var found = _messages.LastOrDefault(m => m.type == "file" && string.Equals(m.filename, safeName, StringComparison.OrdinalIgnoreCase));
            if (found != null && !string.IsNullOrEmpty(found.localPath) && File.Exists(found.localPath))
                return found.localPath;
        }
        return null;
    }

    private void OnHostPeerConnected(string remoteIp, string peerName, string pin)
    {
        if (string.IsNullOrEmpty(_targetIp) || _status is "idle" or "error")
        {
            CloseWsOnly();
            _manualDisconnect = false;
            _isHostingRoom = true;
            _targetIp = remoteIp;
            _targetPort = _hostServer.Port;
            _targetPin = pin;
            _targetName = peerName;
            _roomKey = Regex.Replace(remoteIp, @"[^0-9.]", "_");
            _status = "connected";
            _error = "";
            _onlineCount = 2;
            lock (_sync)
            {
                _messages.Clear();
                _messages.AddRange(LoadHistory(_roomKey));
                RefreshDownloadedFlagsLocked();
            }
            NotifyChanged();
        }
    }

    private void OnHostIncomingText(string id, string sender, string text, long ts)
    {
        var msg = new WendyMsg
        {
            id = id, sender = sender, type = "text", text = text,
            mimeType = "text/plain", timestamp = ts, isMine = false, status = "done", progress = 100
        };
        bool added = UpsertAndSave(msg);
        NotifyChanged();
        if (added) IncomingNotification?.Invoke($"WendyDrop · {sender}", text);
    }

    private void OnHostIncomingFile(string id, string sender, string filename, long size, string localPath)
    {
        var msg = new WendyMsg
        {
            id = id, sender = sender, type = "file", filename = filename, size = size,
            url = $"/files/{Uri.EscapeDataString(filename)}", mimeType = GuessMime(filename),
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            isMine = false, status = "done", progress = 100, downloaded = true, localPath = localPath
        };
        bool added = UpsertAndSave(msg);
        NotifyChanged();
        if (added) IncomingNotification?.Invoke($"WendyDrop · {sender}", $"Файл: {filename}");
    }

    public string GetNickname() => _nickname;

    public string SetNickname(string raw)
    {
        string clean = (raw ?? "").Trim();
        if (clean.Length > 24) clean = clean[..24];
        if (string.IsNullOrEmpty(clean)) return _nickname;
        _nickname = clean;
        try { File.WriteAllText(_nickFile, clean, Encoding.UTF8); } catch { }
        if (_status == "connected")
        {
            _ = SendWsJsonAsync(new { type = "hello", deviceName = clean, deviceType = "windows" });
        }
        NotifyChanged();
        return _nickname;
    }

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

    public object GetStateObject()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        PruneExpiredPeers(now);
        var peerList = _peers.Values.OrderBy(p => p.name, StringComparer.OrdinalIgnoreCase).ToList();
        List<WendyMsg> msgCopy;
        lock (_sync)
        {
            RefreshDownloadedFlagsLocked();
            msgCopy = _messages.Select(CloneMsg).ToList();
        }
        return new
        {
            available = true,
            host = "pc",
            myPin = _myPin,
            myHostPort = _hostServer.Port,
            status = _status,
            error = _error,
            localName = _nickname,
            soundEnabled = _soundEnabled,
            onlineCount = _onlineCount,
            targetName = _targetName,
            targetIp = _targetIp,
            targetPort = _targetPort,
            targetPin = _targetPin,
            peers = peerList,
            messages = msgCopy
        };
    }

    public void SetNotificationSound(bool enabled)
    {
        _soundEnabled = enabled;
        try { File.WriteAllText(_soundFile, enabled ? "1" : "0", Encoding.UTF8); } catch { }
        NotifyChanged();
    }

    private static void CleanupTempLeftovers()
    {
        try
        {
            foreach (string sub in new[] { "lumina_wendy_zip", "lumina_wendy_up" })
            {
                string dir = Path.Combine(Path.GetTempPath(), sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.EnumerateFiles(dir))
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { }
    }

    public void ConnectByTarget(string ip, int port, string pin, string name)
    {
        string cleanIp = (ip ?? "").Trim();
        if (string.IsNullOrEmpty(cleanIp)) return;
        int safePort = port is > 0 and <= 65535 ? port : 8080;
        string cleanName = string.IsNullOrWhiteSpace(name) ? $"WendyDrop ({cleanIp})" : name.Trim();

        CloseWsOnly();
        int gen = Interlocked.Increment(ref _connectGeneration);
        _manualDisconnect = false;
        _isHostingRoom = false;
        _reconnectAttempt = 0;
        _targetIp = cleanIp;
        _targetPort = safePort;
        _targetPin = (pin ?? "").Trim();
        _targetName = cleanName;
        _roomKey = Regex.Replace(cleanIp, @"[^0-9.]", "_");
        _error = "";
        _status = "connecting";
        _onlineCount = 1;

        lock (_sync)
        {
            _pendingTexts.Clear();
            _messages.Clear();
            _messages.AddRange(LoadHistory(_roomKey));
            RefreshDownloadedFlagsLocked();
        }

        NotifyChanged();
        _ = ConnectWsLoopAsync(gen);
    }

    public async Task ConnectByPinAsync(string pin)
    {
        string clean = (pin ?? "").Trim();
        if (!Regex.IsMatch(clean, @"^\d{5}$"))
        {
            _error = "Введи ровно 5 цифр PIN-кода";
            NotifyChanged();
            return;
        }
        _status = "connecting";
        _error = "";
        NotifyChanged();
        TouchDiscovery();

        WendyPeerDto? match = _peers.Values.FirstOrDefault(p => p.pin == clean);
        for (int i = 0; i < 12 && match == null; i++)
        {
            await Task.Delay(150).ConfigureAwait(false);
            match = _peers.Values.FirstOrDefault(p => p.pin == clean);
        }

        // If peers omit PIN in UDP beacon for privacy, try discovered peers directly with the entered PIN.
        if (match == null)
        {
            var candidates = _peers.Values.Where(p => string.IsNullOrEmpty(p.pin)).ToList();
            if (candidates.Count == 1)
            {
                match = candidates[0];
            }
            else if (candidates.Count > 1)
            {
                foreach (var c in candidates)
                {
                    if (await ProbeWsPinAsync(c.ip, c.port, clean).ConfigureAwait(false))
                    {
                        match = c;
                        break;
                    }
                }
            }
        }

        if (match == null)
        {
            _status = "error";
            _error = $"Комната WendyDrop с PIN {clean} не найдена в Wi-Fi";
            NotifyChanged();
            return;
        }
        ConnectByTarget(match.ip, match.port, clean, match.name);
    }

    public void Disconnect()
    {
        _manualDisconnect = true;
        _isHostingRoom = false;
        Interlocked.Increment(ref _connectGeneration);
        _reconnectAttempt = 0;
        lock (_sync) { _pendingTexts.Clear(); PersistLocked(); }
        CloseWsOnly();
        _targetIp = "";
        _targetPort = 0;
        _targetPin = "";
        _targetName = "";
        _status = "idle";
        _error = "";
        _onlineCount = 1;
        NotifyChanged();
    }

    public bool SendText(string text)
    {
        string clean = (text ?? "").Trim();
        if (string.IsNullOrEmpty(clean) || string.IsNullOrEmpty(_targetIp)) return false;

        var msg = new WendyMsg
        {
            id = Guid.NewGuid().ToString(),
            sender = _nickname,
            type = "text",
            text = clean,
            mimeType = "text/plain",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            isMine = true,
            status = (_isHostingRoom || _status == "connected") ? "done" : "sending",
            progress = 100
        };
        UpsertAndSave(msg);

        if (_isHostingRoom)
        {
            _ = _hostServer.BroadcastJsonAsync(new { type = "text", id = msg.id, sender = _nickname, text = clean, timestamp = msg.timestamp });
            NotifyChanged();
            return true;
        }

        if (_status == "connected" && _ws?.State == WebSocketState.Open)
        {
            _ = SendWsJsonAsync(new { type = "text", id = msg.id, sender = _nickname, text = clean, timestamp = msg.timestamp });
            NotifyChanged();
            return true;
        }

        lock (_sync) { _pendingTexts.Add(msg); }
        if (!_manualDisconnect && _status != "connecting")
        {
            _status = "reconnecting";
            _error = "";
            NotifyChanged();
            int gen = Volatile.Read(ref _connectGeneration);
            _ = ConnectWsLoopAsync(gen);
        }
        else
        {
            NotifyChanged();
        }
        return true;
    }

    public void DeleteMessage(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        CancelTransfer(id);
        lock (_sync)
        {
            int removed = _messages.RemoveAll(m => m.id == id);
            if (removed > 0) PersistLocked();
        }
        NotifyChanged();
    }

    public void CancelTransfer(string id)
    {
        _batchCancelRequested = true;
        if (!string.IsNullOrWhiteSpace(id) && _activeTransfers.TryRemove(id, out var cts))
        {
            try { cts.Cancel(); } catch { }
        }
        else
        {
            foreach (var kv in _activeTransfers)
            {
                if (_activeTransfers.TryRemove(kv.Key, out var activeCts))
                {
                    try { activeCts.Cancel(); } catch { }
                }
            }
        }
        bool changed = false;
        lock (_sync)
        {
            int removed = string.IsNullOrWhiteSpace(id)
                ? _messages.RemoveAll(m => m.status is "uploading" or "downloading")
                : _messages.RemoveAll(m => m.id == id && m.status is "uploading" or "downloading");
            if (removed > 0)
            {
                PersistLocked();
                changed = true;
            }
        }
        if (changed) NotifyChanged();
    }

    public void ClearHistory()
    {
        if (string.IsNullOrEmpty(_roomKey)) return;
        lock (_sync)
        {
            _messages.Clear();
            string path = HistoryFilePath(_roomKey);
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
        NotifyChanged();
    }

    public async Task UploadLocalFilesAsync(IEnumerable<string> paths)
    {
        if (string.IsNullOrEmpty(_targetIp)) return;
        _batchCancelRequested = false;

        foreach (string p in paths)
        {
            if (_batchCancelRequested || string.IsNullOrEmpty(_targetIp)) break;
            if (File.Exists(p))
            {
                string name = SanitizeFileName(Path.GetFileName(p));
                long size = new FileInfo(p).Length;
                await using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
                await UploadStreamInternalAsync(fs, name, size, p).ConfigureAwait(false);
            }
            else if (Directory.Exists(p))
            {
                await UploadDirectoryAsZipAsync(p).ConfigureAwait(false);
            }
            if (_batchCancelRequested) break;
        }
    }

    private async Task UploadDirectoryAsZipAsync(string dirPath)
    {
        if (string.IsNullOrEmpty(_targetIp) || !Directory.Exists(dirPath)) return;
        string folderName = SanitizeFileName(new DirectoryInfo(dirPath).Name);
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "folder";
        string zipName = $"{folderName}.zip";
        string id = Guid.NewGuid().ToString();

        var fileList = new List<(string FullPath, string RelPath, long Size)>();
        long totalBytes = 0;
        try
        {
            foreach (string full in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    long len = new FileInfo(full).Length;
                    string rel = Path.GetRelativePath(dirPath, full).Replace('\\', '/');
                    fileList.Add((full, rel, len));
                    totalBytes += len;
                }
                catch { }
            }
        }
        catch { }

        var msg = new WendyMsg
        {
            id = id,
            sender = _nickname,
            type = "file",
            filename = zipName,
            size = Math.Max(0, totalBytes),
            loadedBytes = 0,
            mimeType = "application/zip",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            isMine = true,
            status = "uploading",
            stageText = "Подготовка папки",
            progress = 0,
            downloaded = false,
            localPath = ""
        };
        UpsertAndSave(msg);
        NotifyChanged();

        var cts = new CancellationTokenSource();
        _activeTransfers[id] = cts;
        string tempDir = Path.Combine(Path.GetTempPath(), "lumina_wendy_zip");
        Directory.CreateDirectory(tempDir);
        string tempZipPath = Path.Combine(tempDir, $"{id}.zip");

        try
        {
            long copiedTotal = 0;
            long lastTick = 0;
            byte[] buf = new byte[256 * 1024];

            await using (var zipFs = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
            using (var archive = new ZipArchive(zipFs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (full, rel, _) in fileList)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    string entryPath = $"{folderName}/{rel}";
                    ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.NoCompression);
                    await using Stream entryStream = entry.Open();
                    await using var srcFs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024, useAsync: true);
                    int read;
                    while ((read = await srcFs.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        await entryStream.WriteAsync(buf.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                        copiedTotal += read;
                        long tick = Environment.TickCount64;
                        if (tick - lastTick >= 150)
                        {
                            lastTick = tick;
                            msg.loadedBytes = copiedTotal;
                            msg.progress = totalBytes > 0 ? (int)Math.Clamp(copiedTotal * 100L / totalBytes, 1, 99) : 50;
                            NotifyChanged();
                        }
                    }
                }
            }

            cts.Token.ThrowIfCancellationRequested();
            long zipSize = new FileInfo(tempZipPath).Length;
            msg.stageText = "";
            msg.size = zipSize;
            msg.loadedBytes = 0;
            msg.progress = 0;
            NotifyChanged();

            await using var uploadStream = new FileStream(tempZipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, useAsync: true);
            await UploadStreamInternalAsync(uploadStream, zipName, zipSize, "", id, cts).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (_messages.RemoveAll(m => m.id == id) > 0) PersistLocked();
            }
            NotifyChanged();
        }
        catch (Exception ex)
        {
            msg.stageText = "";
            msg.status = "error";
            _error = $"Не удалось упаковать {folderName}: {ex.Message}";
            UpsertAndSave(msg);
            NotifyChanged();
        }
        finally
        {
            _activeTransfers.TryRemove(id, out _);
            cts.Dispose();
            try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
        }
    }

    public async Task<(bool Ok, string? Error)> UploadStreamInternalAsync(
        Stream source,
        string rawFileName,
        long sizeBytes,
        string localSourcePath = "",
        string? existingMsgId = null,
        CancellationTokenSource? existingCts = null)
    {
        if (string.IsNullOrEmpty(_targetIp)) return (false, "not_connected");
        string safeName = SanitizeFileName(rawFileName);
        string id = string.IsNullOrEmpty(existingMsgId) ? Guid.NewGuid().ToString() : existingMsgId;

        if (_isHostingRoom)
        {
            string storedPath = !string.IsNullOrEmpty(localSourcePath) && File.Exists(localSourcePath)
                ? localSourcePath
                : AllocateUniquePath(_downloadsDir, safeName);
            if (storedPath != localSourcePath)
            {
                await using var outFs = new FileStream(storedPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                await source.CopyToAsync(outFs, 65536).ConfigureAwait(false);
            }
            long actualSize = new FileInfo(storedPath).Length;
            string hostName = Path.GetFileName(storedPath);
            string hostUrl = $"/files/{Uri.EscapeDataString(hostName)}";
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var hostMsg = new WendyMsg
            {
                id = id, sender = _nickname, type = "file", filename = hostName, size = actualSize,
                url = hostUrl, mimeType = GuessMime(hostName), timestamp = ts, isMine = true,
                status = "done", progress = 100, downloaded = true, localPath = storedPath
            };
            UpsertAndSave(hostMsg);
            await _hostServer.BroadcastJsonAsync(new { type = "file", id, sender = _nickname, filename = hostName, size = actualSize, url = hostUrl, timestamp = ts }).ConfigureAwait(false);
            NotifyChanged();
            return (true, null);
        }

        string baseUrl = $"http://{_targetIp}:{_targetPort}";

        WendyMsg msg;
        lock (_sync)
        {
            msg = _messages.FirstOrDefault(m => m.id == id) ?? new WendyMsg();
        }
        msg.id = id;
        msg.sender = _nickname;
        msg.type = "file";
        msg.filename = safeName;
        msg.size = Math.Max(0, sizeBytes);
        msg.loadedBytes = 0;
        msg.mimeType = GuessMime(safeName);
        if (msg.timestamp == 0) msg.timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        msg.isMine = true;
        msg.status = "uploading";
        msg.stageText = "";
        msg.progress = 0;
        msg.downloaded = !string.IsNullOrEmpty(localSourcePath) && File.Exists(localSourcePath);
        msg.localPath = localSourcePath;
        UpsertAndSave(msg);
        NotifyChanged();

        var cts = existingCts ?? new CancellationTokenSource();
        _activeTransfers[id] = cts;

        try
        {
            var progressStream = new ProgressReadStream(source, sizeBytes, (pct, loaded) =>
            {
                if (msg.progress != pct || Math.Abs(loaded - msg.loadedBytes) >= 128 * 1024)
                {
                    msg.progress = pct;
                    msg.loadedBytes = loaded;
                    NotifyChanged();
                }
            });
            var streamContent = new StreamContent(progressStream, 65536);
            streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            if (sizeBytes >= 0) streamContent.Headers.ContentLength = sizeBytes;

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/upload?filename={Uri.EscapeDataString(safeName)}");
            req.Headers.Add("X-Filename", Uri.EscapeDataString(safeName));
            req.Headers.Add("X-Sender", Uri.EscapeDataString(_nickname));
            req.Headers.Add("X-Message-Id", id);
            req.Content = streamContent;

            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}");

            string finalUrl = $"{baseUrl}/files/{Uri.EscapeDataString(safeName)}";
            long finalSize = Math.Max(0, sizeBytes);
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()))
                    finalUrl = u.GetString()!;
                if (doc.RootElement.TryGetProperty("filename", out var fn) && fn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fn.GetString()))
                    safeName = fn.GetString()!;
                if (doc.RootElement.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long sv) && sv > 0)
                    finalSize = sv;
            }
            catch { }

            msg.filename = safeName;
            msg.size = finalSize;
            msg.loadedBytes = finalSize;
            msg.url = finalUrl;
            msg.status = "done";
            msg.progress = 100;
            UpsertAndSave(msg);
            NotifyChanged();
            return (true, null);
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (_messages.RemoveAll(m => m.id == id) > 0) PersistLocked();
            }
            NotifyChanged();
            return (false, "canceled");
        }
        catch (Exception ex)
        {
            msg.status = "error";
            _error = $"Не удалось отправить {safeName}: {ex.Message}";
            UpsertAndSave(msg);
            NotifyChanged();
            return (false, ex.Message);
        }
        finally
        {
            if (existingCts == null)
            {
                _activeTransfers.TryRemove(id, out _);
                cts.Dispose();
            }
        }
    }

    public async Task DownloadOrOpenAsync(string msgId, string fileUrl, string filename, bool forceDownload)
    {
        WendyMsg? existing;
        lock (_sync)
        {
            existing = _messages.FirstOrDefault(m => m.id == msgId);
            if (!forceDownload && existing != null && !string.IsNullOrEmpty(existing.localPath) && File.Exists(existing.localPath))
            {
                OpenWithShell(existing.localPath);
                return;
            }
        }

        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(filename) ? "file" : filename);
        if (string.IsNullOrWhiteSpace(fileUrl)) return;
        if (fileUrl.StartsWith("/", StringComparison.Ordinal))
        {
            if (_isHostingRoom && existing != null && !string.IsNullOrEmpty(existing.localPath) && File.Exists(existing.localPath))
            {
                OpenWithShell(existing.localPath);
                return;
            }
            if (!string.IsNullOrEmpty(_targetIp) && _targetPort > 0)
            {
                fileUrl = $"http://{_targetIp}:{_targetPort}{fileUrl}";
            }
        }

        if (existing != null)
        {
            existing.status = "downloading";
            existing.progress = 0;
            NotifyChanged();
        }

        try
        {
            using var resp = await _http.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? (existing?.size ?? 0);
            string dst = UniqueFilePath(_downloadsDir, safeName);

            await using var remoteStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await using (var fs = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buf = new byte[65536];
                long done = 0;
                long lastEmit = 0;
                int read;
                while ((read = await remoteStream.ReadAsync(buf).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read)).ConfigureAwait(false);
                    done += read;
                    long tick = Environment.TickCount64;
                    if (existing != null && total > 0 && tick - lastEmit >= 100)
                    {
                        lastEmit = tick;
                        existing.progress = (int)Math.Clamp(done * 100L / total, 1, 99);
                        NotifyChanged();
                    }
                }
            }

            if (existing != null)
            {
                existing.status = "done";
                existing.progress = 100;
                existing.downloaded = true;
                existing.localPath = dst;
                UpsertAndSave(existing);
            }
            NotifyChanged();
            OpenWithShell(dst);
        }
        catch (Exception ex)
        {
            if (existing != null)
            {
                existing.status = "error";
                UpsertAndSave(existing);
            }
            _error = $"Не удалось скачать {safeName}: {ex.Message}";
            NotifyChanged();
        }
    }

    public async Task<(bool Ok, byte[] Bytes, string ContentType)> ProxyRemoteFileAsync(string url)
    {
        if (url.StartsWith("/files/", StringComparison.Ordinal))
        {
            string name = SanitizeFileName(Uri.UnescapeDataString(url["/files/".Length..]).Trim('/'));
            string? local = ResolveLocalFilePath(name);
            if (string.IsNullOrEmpty(local))
            {
                string cand = Path.Combine(_downloadsDir, name);
                if (File.Exists(cand)) local = cand;
            }
            if (!string.IsNullOrEmpty(local) && File.Exists(local) && new FileInfo(local).Length <= 25 * 1024 * 1024)
            {
                return (true, await File.ReadAllBytesAsync(local).ConfigureAwait(false), GuessMime(name));
            }
            return (false, [], "");
        }
        if (string.IsNullOrEmpty(_targetIp) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (false, [], "");
        if (!string.Equals(uri.Host, _targetIp, StringComparison.OrdinalIgnoreCase)) return (false, [], "");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var resp = await _http.GetAsync(uri, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, [], "");
            if (resp.Content.Headers.ContentLength > 25 * 1024 * 1024) return (false, [], "");
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            string ext = Path.GetExtension(uri.AbsolutePath);
            return (true, bytes, GuessMime($"x{ext}"));
        }
        catch
        {
            return (false, [], "");
        }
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

    private WendyMsg? ParseWireMsg(JsonElement el)
    {
        string type = (el.TryGetProperty("type", out var tEl) ? tEl.GetString() : "")?.Trim().ToLowerInvariant() ?? "text";
        string filename = el.TryGetProperty("filename", out var fn) ? (fn.GetString() ?? "").Trim() : "";
        if (string.IsNullOrEmpty(filename) && el.TryGetProperty("fileName", out var fn2)) filename = (fn2.GetString() ?? "").Trim();
        bool isFile = type == "file" || !string.IsNullOrEmpty(filename);

        string id = el.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "").Trim() : "";
        if (string.IsNullOrEmpty(id)) id = Guid.NewGuid().ToString();
        string sender = el.TryGetProperty("sender", out var sEl) ? (sEl.GetString() ?? "").Trim() : "";
        if (string.IsNullOrEmpty(sender)) sender = "Собеседник";
        long ts = el.TryGetProperty("timestamp", out var tsEl) && tsEl.TryGetInt64(out long tsVal) ? tsVal : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (isFile)
        {
            string url = el.TryGetProperty("url", out var uEl) ? (uEl.GetString() ?? "").Trim() : "";
            if (url.StartsWith("/", StringComparison.Ordinal) && !string.IsNullOrEmpty(_targetIp) && _targetPort > 0)
                url = $"http://{_targetIp}:{_targetPort}{url}";
            else if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(filename))
                url = $"http://{_targetIp}:{_targetPort}/files/{Uri.EscapeDataString(filename)}";
            long sz = el.TryGetProperty("size", out var szEl) && szEl.TryGetInt64(out long szVal) ? szVal : 0;
            return new WendyMsg
            {
                id = id, sender = sender, type = "file", filename = string.IsNullOrEmpty(filename) ? "file" : filename,
                size = sz, url = url, mimeType = GuessMime(filename), timestamp = ts, isMine = sender == _nickname
            };
        }

        string text = el.TryGetProperty("text", out var txEl) ? (txEl.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(text)) return null;
        return new WendyMsg { id = id, sender = sender, type = "text", text = text, mimeType = "text/plain", timestamp = ts, isMine = sender == _nickname };
    }

    private bool UpsertAndSave(WendyMsg msg)
    {
        lock (_sync)
        {
            bool added = UpsertMessageLocked(msg);
            PersistLocked();
            return added;
        }
    }

    private bool UpsertMessageLocked(WendyMsg msg)
    {
        int idx = _messages.FindIndex(m => m.id == msg.id);
        bool added = false;
        if (idx >= 0)
        {
            var prev = _messages[idx];
            if (prev.isMine) msg.isMine = true;
            if (prev.downloaded && !msg.downloaded) { msg.downloaded = true; msg.localPath = prev.localPath; }
            _messages[idx] = msg;
        }
        else
        {
            bool dup = _messages.Any(m => m.sender == msg.sender && m.type == msg.type && m.text == msg.text && m.filename == msg.filename && Math.Abs(m.timestamp - msg.timestamp) < 1500);
            if (!dup)
            {
                _messages.Add(msg);
                added = true;
            }
        }
        while (_messages.Count > 250) _messages.RemoveAt(0);
        return added;
    }

    private void RefreshDownloadedFlagsLocked()
    {
        foreach (var m in _messages)
        {
            if (m.type != "file") continue;
            if (!string.IsNullOrEmpty(m.localPath) && File.Exists(m.localPath))
            {
                m.downloaded = true;
            }
            else
            {
                m.downloaded = false;
                m.localPath = "";
            }
        }
    }

    private void PersistLocked()
    {
        if (string.IsNullOrEmpty(_roomKey)) return;
        try { File.WriteAllText(HistoryFilePath(_roomKey), JsonSerializer.Serialize(_messages), Encoding.UTF8); } catch { }
    }

    private List<WendyMsg> LoadHistory(string key)
    {
        try
        {
            string p = HistoryFilePath(key);
            if (!File.Exists(p)) return [];
            return JsonSerializer.Deserialize<List<WendyMsg>>(File.ReadAllText(p, Encoding.UTF8)) ?? [];
        }
        catch { return []; }
    }

    private string HistoryFilePath(string key) => Path.Combine(_storageDir, $"history_{key}.json");

    private void CloseWsOnly()
    {
        try { _wsCts?.Cancel(); } catch { }
        try { _ws?.Dispose(); } catch { }
        _ws = null;
        _wsCts = null;
    }

    private bool PruneExpiredPeers(long nowMs)
    {
        bool changed = false;
        foreach (var kv in _peers)
        {
            if (nowMs - kv.Value.lastSeenMs > 15000)
            {
                if (_peers.TryRemove(kv.Key, out _)) changed = true;
            }
        }
        return changed;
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
                    if (ipBytes[0] == 100 && ipBytes[1] >= 64 && ipBytes[1] <= 127) continue; // Skip CGNAT/Tailscale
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

    public static string SanitizePublicFileName(string raw) => SanitizeFileName(raw);

    public static string AllocateUniquePath(string dir, string name) => UniqueFilePath(dir, name);

    private static void OpenWithShell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }

    private static string UniqueFilePath(string dir, string name)
    {
        string dst = Path.Combine(dir, name);
        if (!File.Exists(dst)) return dst;
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        int i = 1;
        while (File.Exists(dst)) dst = Path.Combine(dir, $"{stem}_{i++}{ext}");
        return dst;
    }

    private static string SanitizeFileName(string raw) =>
        string.IsNullOrWhiteSpace(raw) ? "file" : Regex.Replace(raw.Trim(), @"[\\/:*?""<>|]", "_");

    private static string BuildAsciiFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(c is >= (char)0x20 and <= (char)0x7E && c != '"' && c != '\\' ? c : '_');
        }
        string clean = sb.ToString().Trim();
        return string.IsNullOrEmpty(clean) ? "file.bin" : clean;
    }

    private static string GuessMime(string name)
    {
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".svg" => "image/svg+xml",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            ".mkv" => "video/x-matroska",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            ".m4a" => "audio/mp4",
            ".pdf" => "application/pdf",
            ".txt" or ".log" => "text/plain; charset=utf-8",
            ".json" => "application/json",
            ".zip" => "application/zip",
            ".7z" => "application/x-7z-compressed",
            ".rar" => "application/vnd.rar",
            ".apk" => "application/vnd.android.package-archive",
            _ => "application/octet-stream"
        };
    }

    private static WendyMsg CloneMsg(WendyMsg m) => new()
    {
        id = m.id, sender = m.sender, type = m.type, text = m.text, filename = m.filename,
        size = m.size, loadedBytes = m.loadedBytes, url = m.url, mimeType = m.mimeType, timestamp = m.timestamp,
        isMine = m.isMine, status = m.status, stageText = m.stageText, progress = m.progress, downloaded = m.downloaded, localPath = m.localPath
    };

    private void NotifyChanged() => StateChanged?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _manualDisconnect = true;
        try { _hostServer.Dispose(); } catch { }
        StopDiscovery();
        CloseWsOnly();
        _http.Dispose();
    }

    private sealed class ProgressReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _total;
        private readonly Action<int, long> _onProgress;
        private long _read;
        private long _lastTick;

        public ProgressReadStream(Stream inner, long total, Action<int, long> onProgress)
        {
            _inner = inner;
            _total = total;
            _onProgress = onProgress;
        }

        public override bool CanRead => true;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _total;
        public override long Position { get => _inner.CanSeek ? _inner.Position : _read; set { if (_inner.CanSeek) _inner.Position = value; else throw new NotSupportedException(); } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = _inner.Read(buffer, offset, count);
            Report(n);
            return n;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Report(n);
            return n;
        }
        private void Report(int n)
        {
            if (n <= 0 || _total <= 0) return;
            _read += n;
            long tick = Environment.TickCount64;
            if (tick - _lastTick >= 150)
            {
                _lastTick = tick;
                _onProgress((int)Math.Clamp(_read * 100L / _total, 1, 99), _read);
            }
        }
        public override long Seek(long offset, SeekOrigin origin) => _inner.CanSeek ? _inner.Seek(offset, origin) : throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
