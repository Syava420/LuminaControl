using System;
using System.IO;
using System.Text.Json;

namespace LuminaControl.Remote;

/// <summary>
/// Persists incoming Phone Finder photos and audio clips into a local folder so evidence
/// survives even if Firebase or the web portal becomes unavailable.
/// </summary>
public static class FinderArchiveStore
{
    public static string GetRoomFolder(string roomKey)
    {
        string safeRoom = string.IsNullOrWhiteSpace(roomKey) ? "default" : roomKey.Trim();
        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LuminaControl",
            "FinderArchive",
            safeRoom);
        Directory.CreateDirectory(baseDir);
        return baseDir;
    }

    public static int SaveFromRoomSnapshot(string roomKey, JsonElement root)
    {
        if (string.IsNullOrWhiteSpace(roomKey)) return 0;
        int savedCount = 0;

        if (root.TryGetProperty("inboxMedia", out var inboxEl) && inboxEl.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in inboxEl.EnumerateObject())
            {
                if (TrySaveMediaElement(roomKey, prop.Name, prop.Value))
                    savedCount++;
            }
        }

        if (root.TryGetProperty("photo", out var photoEl) && photoEl.ValueKind == JsonValueKind.Object)
        {
            if (photoEl.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                long ts = photoEl.TryGetProperty("timestampMs", out var t) && t.TryGetInt64(out long tv) ? tv : 0;
                string facing = photoEl.TryGetProperty("facing", out var f) ? (f.GetString() ?? "cam") : "cam";
                if (TrySaveMediaElement(roomKey, $"photo_{ts}_{facing}", photoEl, defaultKind: "photo"))
                    savedCount++;
            }
        }

        if (root.TryGetProperty("audio", out var audioEl) && audioEl.ValueKind == JsonValueKind.Object)
        {
            if (audioEl.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                long ts = audioEl.TryGetProperty("timestampMs", out var t) && t.TryGetInt64(out long tv) ? tv : 0;
                if (TrySaveMediaElement(roomKey, $"audio_{ts}", audioEl, defaultKind: "audio"))
                    savedCount++;
            }
        }

        return savedCount;
    }

    public static int CountSavedFiles(string roomKey)
    {
        if (string.IsNullOrWhiteSpace(roomKey)) return 0;
        string dir = GetRoomFolder(roomKey);
        return Directory.Exists(dir) ? Directory.GetFiles(dir).Length : 0;
    }

    public static void ClearRoomArchive(string roomKey)
    {
        if (string.IsNullOrWhiteSpace(roomKey)) return;
        string dir = GetRoomFolder(roomKey);
        if (!Directory.Exists(dir)) return;
        foreach (string file in Directory.GetFiles(dir))
        {
            try { File.Delete(file); } catch { }
        }
    }

    private static bool TrySaveMediaElement(string roomKey, string keyHint, JsonElement el, string? defaultKind = null)
    {
        if (!el.TryGetProperty("dataUrl", out var duEl)) return false;
        string? dataUrl = duEl.GetString();
        if (string.IsNullOrWhiteSpace(dataUrl)) return false;

        int commaIdx = dataUrl.IndexOf(',');
        if (commaIdx <= 0 || commaIdx + 1 >= dataUrl.Length) return false;

        string kind = defaultKind
            ?? (el.TryGetProperty("kind", out var kEl) ? (kEl.GetString() ?? "photo") : "photo");
        string facing = el.TryGetProperty("facing", out var fEl) ? (fEl.GetString() ?? "") : "";
        string reason = el.TryGetProperty("reason", out var rEl) ? (rEl.GetString() ?? "manual") : "manual";
        long ts = el.TryGetProperty("timestampMs", out var tEl) && tEl.TryGetInt64(out long tv) ? tv : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        string ext = kind == "audio" ? "m4a" : "jpg";
        string tag = kind == "audio" ? "audio" : (string.IsNullOrWhiteSpace(facing) ? "cam" : facing);
        string stamp = DateTimeOffset.FromUnixTimeMilliseconds(ts).ToLocalTime().ToString("yyyyMMdd_HHmmss");
        string safeReason = SanitizeToken(reason);
        string safeId = SanitizeToken(keyHint);
        if (safeId.Length > 10) safeId = safeId[^10..];

        string fileName = $"{stamp}_{tag}_{safeReason}_{safeId}.{ext}";
        string fullPath = Path.Combine(GetRoomFolder(roomKey), fileName);
        if (File.Exists(fullPath)) return false;

        try
        {
            byte[] bytes = Convert.FromBase64String(dataUrl[(commaIdx + 1)..]);
            File.WriteAllBytes(fullPath, bytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ev";
        Span<char> buf = stackalloc char[Math.Min(raw.Length, 24)];
        int len = 0;
        foreach (char c in raw)
        {
            if (len >= buf.Length) break;
            buf[len++] = char.IsLetterOrDigit(c) ? c : '_';
        }
        return len == 0 ? "ev" : new string(buf[..len]);
    }
}
