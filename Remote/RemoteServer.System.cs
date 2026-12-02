using System;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class RemoteServer
{
    private async Task<bool> TryHandleSystemPostAsync(NetworkStream stream, string path, JsonElement root, string remoteIp, CancellationToken ct)
    {
        switch (path)
        {
            case "/api/adb/connect":
            {
                string requestedIp = GetString(root, "ip");
                string? targetIp = string.IsNullOrWhiteSpace(requestedIp) ? remoteIp : requestedIp;
                var state = await _adb.ConnectAsync(targetIp, ct).ConfigureAwait(false);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
                {
                    ok = state.Connected,
                    state
                }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/adb/screenshot":
            {
                bool forceFallback = GetBool(root, "fallbackOnly");
                var res = await _adb.CaptureToClipboardOrDropAsync(_drop, forceFallback, ct).ConfigureAwait(false);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", res, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/system/reset-input":
            {
                foreach (var kv in _clients)
                {
                    kv.Value.ForceReleaseHeldButtons();
                }

                bool ok = SystemInputController.ReleaseAllStuckInputs(out bool blocked);
                if (blocked) NotifyInputBlocked();

                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
                {
                    ok,
                    blocked,
                    isElevated = StartupManager.IsElevated()
                }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/system/restart":
            {
                bool elevated = GetBool(root, "elevated");
                if (!Program.TryLaunchRestartProcess(elevated, out string? error))
                {
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
                    {
                        ok = false,
                        restarting = false,
                        error = error ?? "Не удалось перезапустить пульт"
                    }, ct).ConfigureAwait(false);
                    return true;
                }

                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
                {
                    ok = true,
                    restarting = true,
                    elevated = elevated || StartupManager.IsElevated()
                }, ct).ConfigureAwait(false);

                _ = Task.Run(async () =>
                {
                    await Task.Delay(180).ConfigureAwait(false);
                    Program.ShutdownForRestart();
                });
                return true;
            }
            default:
                return false;
        }
    }
}
