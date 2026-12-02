using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed class PhoneFinderStatus
{
    public bool HasRoom { get; init; }
    public string DeviceName { get; init; } = "Телефон";
    public bool Online { get; init; }
    public bool Ringing { get; init; }
    public bool AudioRecording { get; init; }
    public int AudioDurationSec { get; init; }
    public bool AudioStreaming { get; init; }
    public int AudioStreamChunks { get; init; }
    public bool CameraBusy { get; init; }
    public bool AutoCaptureEnabled { get; init; }
    public bool OverlayPermitted { get; init; } = true;
    public int BatteryPct { get; init; } = -1;
    public int ArchivedFilesCount { get; init; }
    public bool HasLocation { get; init; }
    public double Lat { get; init; }
    public double Lng { get; init; }
    public double AccuracyM { get; init; }
    public string Provider { get; init; } = string.Empty;
    public long LocationTimestampMs { get; init; }
    public long UpdatedAtMs { get; init; }
    public bool LockMessageActive { get; init; }
    public string LockMessageText { get; init; } = string.Empty;
    public string LockMessagePhone { get; init; } = string.Empty;
    public string ReplyText { get; init; } = string.Empty;
    public long ReplyTimestampMs { get; init; }
    public string LastError { get; init; } = string.Empty;
    public string FinderUrl { get; init; } = string.Empty;
}

/// <summary>
/// Dispatches Phone Finder commands locally over Wi-Fi WebSocket and remotely via Firebase RTDB.
/// </summary>
public sealed class PhoneFinderController : IDisposable
{
    private const string DbBaseUrl = "https://luminacontrol-find-default-rtdb.firebaseio.com";
    private const string HostingBaseUrl = "https://luminacontrol-find.web.app";

    private readonly RemoteManager _remote;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public PhoneFinderController(RemoteManager remote)
    {
        _remote = remote;
    }

    public static string ComputeRoomKey(string accessCode)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"lumina-find:{accessCode.Trim()}"));
        return Convert.ToHexString(hash).ToLowerInvariant()[..32];
    }

    public void SaveAccessCode(string accessCode)
    {
        string clean = accessCode.Trim();
        if (clean.Length < 4) return;
        _remote.Config.FinderAccessCode = clean;
        _remote.Config.FinderRoomKey = ComputeRoomKey(clean);
        _remote.Config.FinderUrl = $"{HostingBaseUrl}/#k={Uri.EscapeDataString(clean)}";
        RemoteSettings.Save(_remote.Config);
    }

    public void RegisterFromPhone(string roomKey, string accessCode, string finderUrl)
    {
        if (string.IsNullOrWhiteSpace(roomKey)) return;
        bool changed = !string.Equals(_remote.Config.FinderRoomKey, roomKey, StringComparison.Ordinal) ||
                       !string.Equals(_remote.Config.FinderAccessCode, accessCode, StringComparison.Ordinal);
        if (!changed) return;

        _remote.Config.FinderRoomKey = roomKey.Trim();
        _remote.Config.FinderAccessCode = accessCode.Trim();
        _remote.Config.FinderUrl = string.IsNullOrWhiteSpace(finderUrl) && !string.IsNullOrWhiteSpace(accessCode)
            ? $"{HostingBaseUrl}/#k={Uri.EscapeDataString(accessCode.Trim())}"
            : finderUrl.Trim();
        RemoteSettings.Save(_remote.Config);
    }

    public string GetEffectiveFinderUrl()
    {
        if (!string.IsNullOrWhiteSpace(_remote.Config.FinderUrl))
            return _remote.Config.FinderUrl;
        if (!string.IsNullOrWhiteSpace(_remote.Config.FinderAccessCode))
            return $"{HostingBaseUrl}/#k={Uri.EscapeDataString(_remote.Config.FinderAccessCode)}";
        return HostingBaseUrl;
    }

    public async Task<(bool localSent, bool cloudSent, string? error)> SendCommandAsync(
        string cmdType,
        int durationSec = 5,
        string? message = null,
        string? phone = null)
    {
        string cmdId = $"pc_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
        bool localSent = _remote.Server.SendFindPhoneCommand(cmdType, cmdId, durationSec, message, phone);
        bool cloudSent = false;
        string? err = null;

        string roomKey = _remote.Config.FinderRoomKey;
        if (!string.IsNullOrWhiteSpace(roomKey))
        {
            try
            {
                string json = JsonSerializer.Serialize(new
                {
                    type = cmdType,
                    cmdId,
                    createdAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    durationSec,
                    message = message ?? "",
                    phone = phone ?? ""
                });
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await _http.PutAsync($"{DbBaseUrl}/phones/{Uri.EscapeDataString(roomKey)}/command.json", content).ConfigureAwait(false);
                cloudSent = resp.IsSuccessStatusCode;
                if (!cloudSent) err = $"Firebase {(int)resp.StatusCode}";
            }
            catch (Exception ex)
            {
                err = ex.Message;
            }
        }
        else if (!localSent)
        {
            err = "Сначала подключите телефон хотя бы раз или введите код доступа из LuminaMobile";
        }

        return (localSent, cloudSent, err);
    }

    public async Task<PhoneFinderStatus> FetchCloudStatusAsync()
    {
        string roomKey = _remote.Config.FinderRoomKey;
        if (string.IsNullOrWhiteSpace(roomKey))
        {
            return new PhoneFinderStatus
            {
                HasRoom = false,
                FinderUrl = GetEffectiveFinderUrl(),
                LastError = "Нет сохранённого кода доступа телефона"
            };
        }

        try
        {
            string raw = await _http.GetStringAsync($"{DbBaseUrl}/phones/{Uri.EscapeDataString(roomKey)}.json").ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw) || raw == "null")
            {
                return new PhoneFinderStatus { HasRoom = true, FinderUrl = GetEffectiveFinderUrl() };
            }

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string devName = "Телефон";
            bool online = false;
            bool ringing = false;
            bool audioRecording = false;
            int audioDur = 0;
            bool audioStreaming = false;
            int audioChunks = 0;
            bool cameraBusy = false;
            bool autoCap = false;
            bool overlayPerm = true;
            int batt = -1;
            long updated = 0;
            string lastErr = "";

            if (root.TryGetProperty("info", out var infoEl) && infoEl.ValueKind == JsonValueKind.Object)
            {
                if (infoEl.TryGetProperty("deviceName", out var dn)) devName = dn.GetString() ?? devName;
                if (infoEl.TryGetProperty("online", out var onl) && onl.ValueKind is JsonValueKind.True or JsonValueKind.False) online = onl.GetBoolean();
                if (infoEl.TryGetProperty("updatedAtMs", out var u) && u.TryGetInt64(out long uv)) updated = uv;
            }
            if (root.TryGetProperty("status", out var stEl) && stEl.ValueKind == JsonValueKind.Object)
            {
                if (stEl.TryGetProperty("deviceName", out var dn)) devName = dn.GetString() ?? devName;
                if (stEl.TryGetProperty("ringing", out var r) && r.ValueKind is JsonValueKind.True or JsonValueKind.False) ringing = r.GetBoolean();
                if (stEl.TryGetProperty("audioRecording", out var ar) && ar.ValueKind is JsonValueKind.True or JsonValueKind.False) audioRecording = ar.GetBoolean();
                if (stEl.TryGetProperty("audioDurationSec", out var ad) && ad.TryGetInt32(out int adv)) audioDur = adv;
                if (stEl.TryGetProperty("audioStreaming", out var ast) && ast.ValueKind is JsonValueKind.True or JsonValueKind.False) audioStreaming = ast.GetBoolean();
                if (stEl.TryGetProperty("audioStreamChunks", out var ac) && ac.TryGetInt32(out int acv)) audioChunks = acv;
                if (stEl.TryGetProperty("cameraBusy", out var cb) && cb.ValueKind is JsonValueKind.True or JsonValueKind.False) cameraBusy = cb.GetBoolean();
                if (stEl.TryGetProperty("autoCaptureEnabled", out var acp) && acp.ValueKind is JsonValueKind.True or JsonValueKind.False) autoCap = acp.GetBoolean();
                if (stEl.TryGetProperty("overlayPermitted", out var ov) && ov.ValueKind is JsonValueKind.True or JsonValueKind.False) overlayPerm = ov.GetBoolean();
                if (stEl.TryGetProperty("batteryPct", out var b) && b.TryGetInt32(out int bv)) batt = bv;
                if (stEl.TryGetProperty("updatedAtMs", out var u) && u.TryGetInt64(out long uv)) updated = Math.Max(updated, uv);
                if (stEl.TryGetProperty("lastError", out var le)) lastErr = le.GetString() ?? "";
            }

            bool hasLoc = false;
            double lat = 0, lng = 0, acc = 0;
            string provider = "";
            long locTs = 0;
            if (root.TryGetProperty("location", out var locEl) && locEl.ValueKind == JsonValueKind.Object)
            {
                if (locEl.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True)
                {
                    hasLoc = true;
                    if (locEl.TryGetProperty("lat", out var la)) lat = la.GetDouble();
                    if (locEl.TryGetProperty("lng", out var ln)) lng = ln.GetDouble();
                    if (locEl.TryGetProperty("accuracyM", out var ac)) acc = ac.GetDouble();
                    if (locEl.TryGetProperty("provider", out var pr)) provider = pr.GetString() ?? "";
                    if (locEl.TryGetProperty("timestampMs", out var ts) && ts.TryGetInt64(out long tsv)) locTs = tsv;
                    if (batt < 0 && locEl.TryGetProperty("batteryPct", out var lb) && lb.TryGetInt32(out int lbv)) batt = lbv;
                }
            }

            bool lockActive = false;
            string lockText = "";
            string lockPhone = "";
            if (root.TryGetProperty("lockMessage", out var lmEl) && lmEl.ValueKind == JsonValueKind.Object)
            {
                if (lmEl.TryGetProperty("active", out var act) && act.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    lockActive = act.GetBoolean();
                if (lmEl.TryGetProperty("message", out var mt)) lockText = mt.GetString() ?? "";
                if (lmEl.TryGetProperty("phone", out var mp)) lockPhone = mp.GetString() ?? "";
            }

            string replyText = "";
            long replyTs = 0;
            if (root.TryGetProperty("reply", out var rpEl) && rpEl.ValueKind == JsonValueKind.Object)
            {
                bool cleared = rpEl.TryGetProperty("cleared", out var cl) && cl.ValueKind == JsonValueKind.True;
                if (!cleared)
                {
                    if (rpEl.TryGetProperty("text", out var rt)) replyText = rt.GetString() ?? "";
                    if (rpEl.TryGetProperty("timestampMs", out var rts) && rts.TryGetInt64(out long rtsv)) replyTs = rtsv;
                }
            }

            FinderArchiveStore.SaveFromRoomSnapshot(roomKey, root);
            int archiveCount = FinderArchiveStore.CountSavedFiles(roomKey);

            return new PhoneFinderStatus
            {
                HasRoom = true,
                DeviceName = devName,
                Online = online,
                Ringing = ringing,
                AudioRecording = audioRecording,
                AudioDurationSec = audioDur,
                AudioStreaming = audioStreaming,
                AudioStreamChunks = audioChunks,
                CameraBusy = cameraBusy,
                AutoCaptureEnabled = autoCap,
                OverlayPermitted = overlayPerm,
                BatteryPct = batt,
                ArchivedFilesCount = archiveCount,
                HasLocation = hasLoc,
                Lat = lat,
                Lng = lng,
                AccuracyM = acc,
                Provider = provider,
                LocationTimestampMs = locTs,
                UpdatedAtMs = updated,
                LockMessageActive = lockActive,
                LockMessageText = lockText,
                LockMessagePhone = lockPhone,
                ReplyText = replyText.Trim(),
                ReplyTimestampMs = replyTs,
                LastError = lastErr,
                FinderUrl = GetEffectiveFinderUrl()
            };
        }
        catch (Exception ex)
        {
            return new PhoneFinderStatus
            {
                HasRoom = true,
                FinderUrl = GetEffectiveFinderUrl(),
                LastError = ex.Message
            };
        }
    }

    public void Dispose() => _http.Dispose();
}
