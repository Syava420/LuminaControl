using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class RemoteServer
{
    private async Task<bool> TryHandleRgbPageAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (!string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(req.Path, "/rgb", StringComparison.Ordinal) &&
            !string.Equals(req.Path, "/rgb/", StringComparison.Ordinal))
        {
            return false;
        }

        byte[] html = HttpHelper.ReadEmbeddedResource("web.rgb.index.html");
        string setCookie = $"lumina_token={_token}; Path=/; SameSite=Lax";
        await HttpHelper.WriteResponseAsync(stream, 200, "OK", "text/html; charset=utf-8", html, setCookie, ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryHandleRgbGetAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (!string.Equals(req.Path, "/api/rgb/state", StringComparison.Ordinal))
            return false;

        await HttpHelper.WriteJsonAsync(stream, 200, "OK", _rgb.GetStateSnapshot(), ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryHandleRgbPostAsync(NetworkStream stream, string path, JsonElement root, CancellationToken ct)
    {
        if (!path.StartsWith("/api/rgb/", StringComparison.Ordinal))
            return false;

        try
        {
            switch (path)
            {
                case "/api/rgb/apply":
                {
                    var state = _rgb.ApplyFromJson(root);
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", state, ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/toggle":
                {
                    _rgb.ToggleOffFromTrayOrPhone();
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", _rgb.GetStateSnapshot(), ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/reapply":
                {
                    _rgb.ReapplyFromTray();
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", _rgb.GetStateSnapshot(), ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/hardware":
                {
                    _rgb.SwitchToHardwareMode();
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", _rgb.GetStateSnapshot(), ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/presets/save":
                {
                    var state = _rgb.SavePresetFromJson(root);
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", state, ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/presets/select":
                {
                    string id = GetString(root, "id");
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { ok = false, error = "Не указан id пресета." }, ct).ConfigureAwait(false);
                        return true;
                    }
                    _rgb.SelectPresetById(id);
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", _rgb.GetStateSnapshot(), ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/presets/delete":
                {
                    string id = GetString(root, "id");
                    var state = _rgb.DeletePreset(id);
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", state, ct).ConfigureAwait(false);
                    return true;
                }
                case "/api/rgb/settings":
                {
                    string mode = DisplayTopologyController.GetDisplayModeState().Mode;
                    var state = _rgb.UpdateSettingsFromJson(root, mode);
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", state, ct).ConfigureAwait(false);
                    return true;
                }
                default:
                    await HttpHelper.WriteJsonAsync(stream, 404, "Not Found", new { ok = false, error = "Маршрут RGB API не найден." }, ct).ConfigureAwait(false);
                    return true;
            }
        }
        catch (KeyNotFoundException ex)
        {
            await HttpHelper.WriteJsonAsync(stream, 404, "Not Found", new { ok = false, error = ex.Message }, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            await HttpHelper.WriteJsonAsync(stream, 500, "Internal Server Error", new { ok = false, error = ex.Message }, ct).ConfigureAwait(false);
            return true;
        }
    }

    private void HandleWsRgbCommand(JsonElement root)
    {
        string action = GetString(root, "action").ToLowerInvariant();
        switch (action)
        {
            case "toggle":
                _rgb.ToggleOffFromTrayOrPhone();
                break;
            case "reapply":
                _rgb.ReapplyFromTray();
                break;
            case "hardware":
                _rgb.SwitchToHardwareMode();
                break;
            case "select_preset":
            {
                string id = GetString(root, "id");
                if (!string.IsNullOrWhiteSpace(id))
                    _rgb.SelectPresetById(id);
                break;
            }
        }
    }
}
