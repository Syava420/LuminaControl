using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

/// <summary>
/// Isolated PC client bridge for WendyDrop compatibility (UDP 45678, WS /ws, /upload, /files).
/// Split across partial files by responsibility: core/rooms, network/WS, transfers, and helpers.
/// </summary>
public sealed partial class WendyPcBridge : IDisposable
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

    private System.Net.Sockets.UdpClient? _udpClient;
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
}
