using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LuminaControl.Remote;

public sealed partial class WendyPcBridge
{
    private const int MaxSharedHistoryMessages = 500;

    public static string NormalizeRoomKey(string? ipOrKey) =>
        Regex.Replace((ipOrKey ?? "").Trim(), @"[^0-9.]", "_");

    private List<WendyMsg> GetHostHistoryCopy(string remoteIp)
    {
        string peerKey = NormalizeRoomKey(remoteIp);
        if (string.IsNullOrEmpty(peerKey)) return [];
        lock (_sync)
        {
            return _messages
                .Where(m => string.Equals(m.roomKey, peerKey, StringComparison.Ordinal))
                .Select(CloneMsg)
                .ToList();
        }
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
            _roomKey = NormalizeRoomKey(remoteIp);
            _status = "connected";
            _error = "";
            _onlineCount = 2;
            lock (_sync)
            {
                RefreshDownloadedFlagsLocked();
            }
            NotifyChanged();
        }
    }

    private void OnHostIncomingText(string id, string sender, string text, long ts, string remoteIp)
    {
        string key = NormalizeRoomKey(remoteIp);
        if (string.IsNullOrEmpty(key)) key = _roomKey;
        var msg = new WendyMsg
        {
            id = id, sender = sender, type = "text", text = text,
            mimeType = "text/plain", timestamp = ts, isMine = false, status = "done", progress = 100,
            roomKey = key
        };
        bool added = UpsertAndSave(msg);
        NotifyChanged();
        if (added) IncomingNotification?.Invoke($"WendyDrop · {sender}", text);
    }

    private void OnHostIncomingFile(string id, string sender, string filename, long size, string localPath, string remoteIp)
    {
        string key = NormalizeRoomKey(remoteIp);
        if (string.IsNullOrEmpty(key)) key = _roomKey;
        var msg = new WendyMsg
        {
            id = id, sender = sender, type = "file", filename = filename, size = size,
            url = $"/files/{Uri.EscapeDataString(filename)}", mimeType = GuessMime(filename),
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            isMine = false, status = "done", progress = 100, downloaded = true, localPath = localPath,
            roomKey = key
        };
        bool added = UpsertAndSave(msg);
        NotifyChanged();
        if (added) IncomingNotification?.Invoke($"WendyDrop · {sender}", $"Файл: {filename}");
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
                size = sz, url = url, mimeType = GuessMime(filename), timestamp = ts, isMine = sender == _nickname,
                roomKey = _roomKey
            };
        }

        string text = el.TryGetProperty("text", out var txEl) ? (txEl.GetString() ?? "") : "";
        if (string.IsNullOrWhiteSpace(text)) return null;
        return new WendyMsg { id = id, sender = sender, type = "text", text = text, mimeType = "text/plain", timestamp = ts, isMine = sender == _nickname, roomKey = _roomKey };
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
            bool dup = _messages.Any(m =>
                m.roomKey == msg.roomKey &&
                m.sender == msg.sender &&
                m.type == msg.type &&
                m.text == msg.text &&
                m.filename == msg.filename &&
                Math.Abs(m.timestamp - msg.timestamp) < 1500);
            if (!dup)
            {
                _messages.Add(msg);
                added = true;
            }
        }
        while (_messages.Count > MaxSharedHistoryMessages) _messages.RemoveAt(0);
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
        try
        {
            string path = SharedHistoryFilePath();
            string tmpPath = path + ".tmp";
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(_messages), Encoding.UTF8);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch { }
    }

    private void LoadSharedHistoryOnStartup()
    {
        lock (_sync)
        {
            _messages.Clear();
            string sharedPath = SharedHistoryFilePath();
            if (File.Exists(sharedPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<WendyMsg>>(File.ReadAllText(sharedPath, Encoding.UTF8));
                    if (loaded != null) _messages.AddRange(loaded);
                }
                catch { }
            }
            else
            {
                var migrated = new List<WendyMsg>();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(_storageDir, "history_*.json"))
                    {
                        if (string.Equals(file, sharedPath, StringComparison.OrdinalIgnoreCase)) continue;
                        string stem = Path.GetFileNameWithoutExtension(file);
                        string room = stem.StartsWith("history_", StringComparison.OrdinalIgnoreCase)
                            ? stem["history_".Length..]
                            : string.Empty;
                        try
                        {
                            var list = JsonSerializer.Deserialize<List<WendyMsg>>(File.ReadAllText(file, Encoding.UTF8));
                            if (list == null) continue;
                            foreach (var m in list)
                            {
                                if (string.IsNullOrEmpty(m.roomKey)) m.roomKey = room;
                                migrated.Add(m);
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                if (migrated.Count > 0)
                {
                    foreach (var m in migrated.OrderBy(x => x.timestamp))
                    {
                        UpsertMessageLocked(m);
                    }
                    PersistLocked();
                }
            }
            RefreshDownloadedFlagsLocked();
        }
    }

    private string SharedHistoryFilePath() => Path.Combine(_storageDir, "history_shared.json");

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
        isMine = m.isMine, status = m.status, stageText = m.stageText, progress = m.progress, downloaded = m.downloaded, localPath = m.localPath,
        roomKey = m.roomKey
    };

    private void NotifyChanged() => StateChanged?.Invoke();
}
