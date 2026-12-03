using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed record AdbScreenshotResult(
    bool Ok,
    bool CopiedToClipboard,
    bool SavedToDrop,
    string ItemId,
    string Message
);

public sealed record AdbWifiStateDto(
    bool Available,
    bool Connected,
    bool Scanning,
    string DeviceEndpoint,
    string TargetIp,
    string StatusText,
    string LastMessage
);

/// <summary>
/// Manages automatic and on-demand Wi-Fi ADB connection to the paired phone via fast TCP port discovery.
/// </summary>
public sealed class AdbWifiController : IDisposable
{
    private const int PortRangeStart = 30000;
    private const int PortRangeEnd = 45000;
    private const int MaxConcurrentProbes = 450;
    private const int PortConnectTimeoutMs = 220;
    private const int AutoConnectCooldownMs = 15000;
    private const int PollIntervalMs = 10000;
    private const int ScreenshotPollIntervalMs = 2500;

    private readonly RemoteConfig _config;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Timer _pollTimer;
    private readonly Timer _screenshotTimer;

    private AdbWifiStateDto _state;
    private Task<AdbWifiStateDto>? _inflightConnect;
    private int _lastKnownPort;
    private long _lastAutoAttemptTickMs;
    private string _lastSeenScreenshotPath = string.Empty;
    private bool _screenshotBaselineInitialized;
    private int _screenshotPollBusy;
    private bool _disposed;

    public event Action<AdbWifiStateDto>? StateChanged;

    public AdbWifiStateDto CurrentState
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public AdbWifiController(RemoteConfig config)
    {
        _config = config;
        string targetIp = NormalizeLanIp(config.AdbTargetIp) ?? RemoteSettings.DefaultAdbTargetIp;
        bool available = ResolveAdbExePath() != null;
        _state = new AdbWifiStateDto(
            Available: available,
            Connected: false,
            Scanning: false,
            DeviceEndpoint: string.Empty,
            TargetIp: targetIp,
            StatusText: available ? "Не подключено" : "ADB не найден",
            LastMessage: string.Empty
        );

        _pollTimer = new Timer(_ => _ = PollStatusAsync(), null, PollIntervalMs, PollIntervalMs);
        _screenshotTimer = new Timer(_ => _ = PollNewPhoneScreenshotAsync(), null, ScreenshotPollIntervalMs, ScreenshotPollIntervalMs);

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(1500, _disposeCts.Token).ConfigureAwait(false);
                var status = await RefreshStatusAsync(_disposeCts.Token).ConfigureAwait(false);
                if (!status.Connected && _config.AdbAutoConnectEnabled)
                {
                    await ConnectAsync(status.TargetIp, isAuto: true, _disposeCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"AdbWifiController: startup check failed: {ex.Message}");
            }
        });
    }

    public void NotifyClientIp(string? remoteIp, bool triggerAutoConnect = true)
    {
        string? lanIp = NormalizeLanIp(remoteIp);
        if (string.IsNullOrEmpty(lanIp))
            return;

        bool ipChanged = false;
        lock (_sync)
        {
            if (_disposed) return;
            if (!string.Equals(_state.TargetIp, lanIp, StringComparison.Ordinal))
            {
                _state = _state with { TargetIp = lanIp };
                _config.AdbTargetIp = lanIp;
                _lastKnownPort = 0;
                ipChanged = true;
            }
        }

        if (ipChanged)
        {
            RemoteSettings.Save(_config);
            StateChanged?.Invoke(CurrentState);
        }

        if (triggerAutoConnect && _config.AdbAutoConnectEnabled)
        {
            ScheduleAutoConnect("client_connected");
        }
    }

    public void ScheduleAutoConnect(string reason)
    {
        if (_disposed || !_config.AdbAutoConnectEnabled)
            return;

        long now = Environment.TickCount64;
        lock (_sync)
        {
            if (_disposed || _state.Connected || _inflightConnect != null)
                return;
            if (_lastAutoAttemptTickMs != 0 && now - _lastAutoAttemptTickMs < AutoConnectCooldownMs)
                return;
            _lastAutoAttemptTickMs = now;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                Logger.Log($"AdbWifiController: auto-connect triggered ({reason})");
                await ConnectAsync(null, isAuto: true, _disposeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Log($"AdbWifiController: auto-connect ({reason}) failed: {ex.Message}");
            }
        });
    }

    public async Task<AdbWifiStateDto> RefreshStatusAsync(CancellationToken ct = default)
    {
        string? adbExe = ResolveAdbExePath();
        if (adbExe == null)
        {
            return UpdateState(s => s with
            {
                Available = false,
                Connected = false,
                DeviceEndpoint = string.Empty,
                StatusText = "ADB не найден"
            });
        }

        var (connectedEndpoint, _) = await QueryWirelessDevicesAsync(adbExe, ct).ConfigureAwait(false);
        return UpdateState(s =>
        {
            bool connected = !string.IsNullOrEmpty(connectedEndpoint);
            return s with
            {
                Available = true,
                Connected = connected,
                DeviceEndpoint = connectedEndpoint,
                StatusText = s.Scanning
                    ? "Поиск порта..."
                    : (connected ? $"Подключено: {connectedEndpoint}" : "Не подключено")
            };
        });
    }

    public Task<AdbWifiStateDto> ConnectAsync(string? overrideIp = null, CancellationToken ct = default)
        => ConnectAsync(overrideIp, isAuto: false, ct);

    public async Task<(bool Ok, byte[]? PngBytes, string? Error)> CaptureScreenshotAsync(CancellationToken ct = default)
    {
        string? adbExe = ResolveAdbExePath();
        if (adbExe == null)
            return (false, null, "Файл adb.exe не найден на ПК");

        var status = await RefreshStatusAsync(ct).ConfigureAwait(false);
        if (!status.Connected)
        {
            status = await ConnectAsync(null, isAuto: false, ct).ConfigureAwait(false);
            if (!status.Connected)
                return (false, null, string.IsNullOrEmpty(status.LastMessage) ? "Телефон не подключён по Wi‑Fi ADB" : status.LastMessage);
        }

        string serialArg = !string.IsNullOrEmpty(status.DeviceEndpoint) ? $"-s {status.DeviceEndpoint} " : string.Empty;
        try
        {
            var psi = new ProcessStartInfo(adbExe, $"{serialArg}exec-out screencap -p")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return (false, null, "Не удалось запустить adb.exe");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, ct);
            timeoutCts.CancelAfter(12000);

            using var ms = new MemoryStream();
            Task copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms, timeoutCts.Token);
            Task<string> errTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await Task.WhenAll(copyTask, proc.WaitForExitAsync(timeoutCts.Token)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (false, null, "Таймаут снятия скриншота по ADB");
            }

            string stderr = (await errTask.ConfigureAwait(false)).Trim();
            byte[] bytes = ms.ToArray();
            bool validPng = bytes.Length > 32 &&
                            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
            if (!validPng)
            {
                string detail = string.IsNullOrEmpty(stderr) ? "некорректные данные PNG" : stderr;
                return (false, null, $"Не удалось снять скриншот: {detail}");
            }

            return (true, bytes, null);
        }
        catch (Exception ex)
        {
            Logger.Log($"AdbWifiController: CaptureScreenshotAsync failed: {ex.Message}");
            return (false, null, $"Ошибка скриншота ADB: {ex.Message}");
        }
    }

    public async Task<AdbScreenshotResult> CaptureToClipboardOrDropAsync(
        DropController drop,
        bool fallbackOnly = false,
        CancellationToken ct = default)
    {
        var (ok, pngBytes, err) = await CaptureScreenshotAsync(ct).ConfigureAwait(false);
        if (!ok || pngBytes == null)
        {
            return new AdbScreenshotResult(false, false, false, string.Empty, err ?? "Не удалось снять скриншот телефона");
        }

        bool copied = !fallbackOnly && ClipboardSyncController.TrySetImagePngWithRetry(pngBytes);
        if (copied)
        {
            return new AdbScreenshotResult(true, true, false, string.Empty, "Скриншот телефона скопирован в буфер ПК (Ctrl+V)");
        }

        var item = drop.AddPcImageBytes(
            pngBytes,
            ".png",
            null,
            direction: "phone_to_pc",
            sender: "Телефон",
            filePrefix: "phone_screen"
        );
        return new AdbScreenshotResult(true, false, true, item.Id, "Буфер ПК недоступен — скриншот сохранён в LuminaDrop");
    }

    private Task<AdbWifiStateDto> ConnectAsync(string? overrideIp, bool isAuto, CancellationToken ct)
    {
        string? candidateIp = NormalizeLanIp(overrideIp);
        lock (_sync)
        {
            if (_disposed)
                return Task.FromResult(_state);

            if (!string.IsNullOrEmpty(candidateIp) && !string.Equals(_state.TargetIp, candidateIp, StringComparison.Ordinal))
            {
                _state = _state with { TargetIp = candidateIp };
                _config.AdbTargetIp = candidateIp;
                _lastKnownPort = 0;
                RemoteSettings.Save(_config);
            }

            if (_inflightConnect != null)
                return _inflightConnect;

            var task = ConnectInternalAsync(_state.TargetIp, isAuto, ct);
            _inflightConnect = task;
            return task;
        }
    }

    private async Task<AdbWifiStateDto> ConnectInternalAsync(string targetIp, bool isAuto, CancellationToken callerCt)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, callerCt);
        CancellationToken ct = linkedCts.Token;

        try
        {
            string? adbExe = ResolveAdbExePath();
            if (adbExe == null)
            {
                return UpdateState(s => s with
                {
                    Available = false,
                    Connected = false,
                    Scanning = false,
                    DeviceEndpoint = string.Empty,
                    StatusText = "ADB не найден",
                    LastMessage = "Файл adb.exe не найден по пути C:\\Android\\Sdk\\platform-tools\\adb.exe"
                });
            }

            var (existingEndpoint, offlineEndpoints) = await QueryWirelessDevicesAsync(adbExe, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(existingEndpoint))
            {
                TryRememberPort(existingEndpoint);
                return UpdateState(s => s with
                {
                    Available = true,
                    Connected = true,
                    Scanning = false,
                    DeviceEndpoint = existingEndpoint,
                    StatusText = $"Подключено: {existingEndpoint}",
                    LastMessage = $"ADB уже подключён ({existingEndpoint})"
                });
            }

            UpdateState(s => s with
            {
                Available = true,
                Connected = false,
                Scanning = true,
                DeviceEndpoint = string.Empty,
                StatusText = "Поиск порта...",
                LastMessage = $"Сканируем {targetIp}..."
            });

            foreach (string stale in offlineEndpoints)
            {
                await RunAdbCommandAsync(adbExe, $"disconnect {stale}", 2000, ct).ConfigureAwait(false);
            }

            string? connectedEndpoint = null;

            // Fast path: try the most recent working port first before scanning all 15,000 ports.
            int cachedPort = Volatile.Read(ref _lastKnownPort);
            if (cachedPort is >= PortRangeStart and <= PortRangeEnd)
            {
                if (await IsPortOpenAsync(targetIp, cachedPort, PortConnectTimeoutMs, ct).ConfigureAwait(false))
                {
                    connectedEndpoint = await TryAdbConnectPortAsync(adbExe, targetIp, cachedPort, ct).ConfigureAwait(false);
                }
            }

            if (string.IsNullOrEmpty(connectedEndpoint))
            {
                connectedEndpoint = await ScanAndConnectAsync(adbExe, targetIp, ct).ConfigureAwait(false);
            }

            if (!string.IsNullOrEmpty(connectedEndpoint))
            {
                TryRememberPort(connectedEndpoint);
                Logger.Log($"AdbWifiController: connected to {connectedEndpoint}");
                return UpdateState(s => s with
                {
                    Available = true,
                    Connected = true,
                    Scanning = false,
                    DeviceEndpoint = connectedEndpoint,
                    StatusText = $"Подключено: {connectedEndpoint}",
                    LastMessage = $"ADB подключён ({connectedEndpoint})"
                });
            }

            if (!isAuto)
            {
                Logger.Log($"AdbWifiController: no wireless ADB port found on {targetIp}");
            }

            return UpdateState(s => s with
            {
                Available = true,
                Connected = false,
                Scanning = false,
                DeviceEndpoint = string.Empty,
                StatusText = "Не подключено",
                LastMessage = $"Телефон {targetIp} не найден — включите «Отладку по Wi‑Fi» на телефоне"
            });
        }
        catch (OperationCanceledException)
        {
            return UpdateState(s => s with
            {
                Scanning = false,
                StatusText = s.Connected ? $"Подключено: {s.DeviceEndpoint}" : "Не подключено"
            });
        }
        catch (Exception ex)
        {
            Logger.Log($"AdbWifiController: ConnectInternalAsync error: {ex.Message}");
            return UpdateState(s => s with
            {
                Connected = false,
                Scanning = false,
                DeviceEndpoint = string.Empty,
                StatusText = "Ошибка ADB",
                LastMessage = $"Ошибка ADB: {ex.Message}"
            });
        }
        finally
        {
            lock (_sync)
            {
                _inflightConnect = null;
            }
        }
    }

    private async Task<string?> ScanAndConnectAsync(string adbExe, string targetIp, CancellationToken ct)
    {
        using var scanCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var probeGate = new SemaphoreSlim(MaxConcurrentProbes, MaxConcurrentProbes);
        using var connectGate = new SemaphoreSlim(1, 1);
        string? winnerEndpoint = null;

        var tasks = new List<Task>(PortRangeEnd - PortRangeStart + 1);
        try
        {
            for (int port = PortRangeStart; port <= PortRangeEnd; port++)
            {
                if (scanCts.IsCancellationRequested)
                    break;

                await probeGate.WaitAsync(scanCts.Token).ConfigureAwait(false);
                if (scanCts.IsCancellationRequested)
                {
                    probeGate.Release();
                    break;
                }

                int p = port;
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        if (!await IsPortOpenAsync(targetIp, p, PortConnectTimeoutMs, scanCts.Token).ConfigureAwait(false))
                            return;

                        await connectGate.WaitAsync(scanCts.Token).ConfigureAwait(false);
                        try
                        {
                            if (Volatile.Read(ref winnerEndpoint) != null || scanCts.IsCancellationRequested)
                                return;

                            string? connected = await TryAdbConnectPortAsync(adbExe, targetIp, p, scanCts.Token).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(connected))
                            {
                                Interlocked.CompareExchange(ref winnerEndpoint, connected, null);
                                scanCts.Cancel();
                            }
                        }
                        finally
                        {
                            connectGate.Release();
                        }
                    }
                    catch (OperationCanceledException) { }
                    finally
                    {
                        probeGate.Release();
                    }
                }, CancellationToken.None));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        }

        return Volatile.Read(ref winnerEndpoint);
    }

    private static async Task<bool> IsPortOpenAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            await client.ConnectAsync(ip, port, timeoutCts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string?> TryAdbConnectPortAsync(string adbExe, string ip, int port, CancellationToken ct)
    {
        string endpoint = $"{ip}:{port}";
        var (exitCode, output) = await RunAdbCommandAsync(adbExe, $"connect {endpoint}", 4000, ct).ConfigureAwait(false);
        if (exitCode != 0 && !output.Contains("connected to", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!output.Contains("connected to", StringComparison.OrdinalIgnoreCase) &&
            !output.Contains("already connected to", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var (verifiedEndpoint, _) = await QueryWirelessDevicesAsync(adbExe, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(verifiedEndpoint))
            return verifiedEndpoint;

        return null;
    }

    private static async Task<(string ConnectedEndpoint, List<string> OfflineEndpoints)> QueryWirelessDevicesAsync(string adbExe, CancellationToken ct)
    {
        var (_, output) = await RunAdbCommandAsync(adbExe, "devices", 3000, ct).ConfigureAwait(false);
        string connected = string.Empty;
        var offline = new List<string>();

        foreach (string rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 ||
                line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("*", StringComparison.Ordinal))
            {
                continue;
            }

            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            string serial = parts[0];
            string state = parts[1];
            bool isWireless = serial.Contains(':', StringComparison.Ordinal) ||
                              serial.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase);
            if (!isWireless)
                continue;

            if (string.Equals(state, "device", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrEmpty(connected))
                    connected = serial;
            }
            else if (string.Equals(state, "offline", StringComparison.OrdinalIgnoreCase))
            {
                offline.Add(serial);
            }
        }

        return (connected, offline);
    }

    private static async Task<(int ExitCode, string Output)> RunAdbCommandAsync(string adbExe, string args, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(adbExe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return (-1, "Failed to start adb.exe");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}";
            return (proc.ExitCode, combined.Trim());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private string? ResolveAdbExePath()
    {
        if (!string.IsNullOrWhiteSpace(_config.AdbPath) && File.Exists(_config.AdbPath))
            return _config.AdbPath;

        if (File.Exists(RemoteSettings.DefaultAdbPath))
            return RemoteSettings.DefaultAdbPath;

        string localSdkAdb = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe");
        if (File.Exists(localSdkAdb))
            return localSdkAdb;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "adb.exe");
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    private static string? NormalizeLanIp(string? rawIp)
    {
        if (string.IsNullOrWhiteSpace(rawIp))
            return null;

        if (!IPAddress.TryParse(rawIp.Trim(), out IPAddress? addr))
            return null;

        if (addr.IsIPv4MappedToIPv6)
            addr = addr.MapToIPv4();

        if (addr.AddressFamily != AddressFamily.InterNetwork)
            return null;

        byte[] b = addr.GetAddressBytes();
        if (b[0] == 127 || (b[0] == 169 && b[1] == 254))
            return null;

        bool isRfc1918 =
            (b[0] == 192 && b[1] == 168) ||
            b[0] == 10 ||
            (b[0] == 172 && b[1] >= 16 && b[1] <= 31);

        return isRfc1918 ? addr.ToString() : null;
    }

    private void TryRememberPort(string endpoint)
    {
        int colon = endpoint.LastIndexOf(':');
        if (colon > 0 && int.TryParse(endpoint[(colon + 1)..], out int port) && port is >= PortRangeStart and <= PortRangeEnd)
        {
            Volatile.Write(ref _lastKnownPort, port);
        }
    }

    private async Task PollStatusAsync()
    {
        if (_disposed) return;
        lock (_sync)
        {
            if (_disposed || _inflightConnect != null)
                return;
        }

        try
        {
            await RefreshStatusAsync(_disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Log($"AdbWifiController: poll error: {ex.Message}");
        }
    }

    private async Task PollNewPhoneScreenshotAsync()
    {
        if (_disposed || Interlocked.CompareExchange(ref _screenshotPollBusy, 1, 0) != 0)
            return;

        try
        {
            AdbWifiStateDto st = CurrentState;
            if (!st.Available || !st.Connected || st.Scanning || string.IsNullOrEmpty(st.DeviceEndpoint))
                return;

            string? adbExe = ResolveAdbExePath();
            if (adbExe == null)
                return;

            string cmd = $"-s {st.DeviceEndpoint} shell \"ls -1t /sdcard/Pictures/Screenshots/* /sdcard/DCIM/Screenshots/* 2>/dev/null | head -n 1\"";
            var (exitCode, output) = await RunAdbCommandAsync(adbExe, cmd, 2000, _disposeCts.Token).ConfigureAwait(false);
            if (exitCode != 0 || string.IsNullOrWhiteSpace(output))
                return;

            string latestPath = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            if (string.IsNullOrEmpty(latestPath) ||
                latestPath.Contains("/.pending-", StringComparison.OrdinalIgnoreCase) ||
                !(latestPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                  latestPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                  latestPath.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                  latestPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            if (!_screenshotBaselineInitialized)
            {
                _lastSeenScreenshotPath = latestPath;
                _screenshotBaselineInitialized = true;
                return;
            }

            if (string.Equals(latestPath, _lastSeenScreenshotPath, StringComparison.Ordinal))
                return;

            _lastSeenScreenshotPath = latestPath;
            await Task.Delay(180, _disposeCts.Token).ConfigureAwait(false);

            byte[]? imageBytes = await ReadRemoteFileBytesAsync(adbExe, st.DeviceEndpoint, latestPath, _disposeCts.Token).ConfigureAwait(false);
            if (imageBytes == null || imageBytes.Length < 64)
                return;

            if (ClipboardSyncController.TrySetImagePngWithRetry(imageBytes))
            {
                Logger.Log($"AdbWifiController: auto-copied phone screenshot to PC clipboard ({latestPath})");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Log($"AdbWifiController: screenshot poll error: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _screenshotPollBusy, 0);
        }
    }

    private static async Task<byte[]?> ReadRemoteFileBytesAsync(string adbExe, string endpoint, string remotePath, CancellationToken ct)
    {
        try
        {
            string escaped = remotePath.Replace("\"", "\\\"");
            var psi = new ProcessStartInfo(adbExe, $"-s {endpoint} exec-out cat \"{escaped}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return null;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(8000);

            using var ms = new MemoryStream();
            await Task.WhenAll(
                proc.StandardOutput.BaseStream.CopyToAsync(ms, timeoutCts.Token),
                proc.WaitForExitAsync(timeoutCts.Token)
            ).ConfigureAwait(false);

            return proc.ExitCode == 0 ? ms.ToArray() : null;
        }
        catch
        {
            return null;
        }
    }

    private AdbWifiStateDto UpdateState(Func<AdbWifiStateDto, AdbWifiStateDto> updater)
    {
        AdbWifiStateDto next;
        bool changed;
        lock (_sync)
        {
            next = updater(_state);
            changed = !Equals(_state, next);
            _state = next;
        }

        if (changed)
        {
            StateChanged?.Invoke(next);
        }

        return next;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { _pollTimer.Dispose(); } catch { }
        try { _screenshotTimer.Dispose(); } catch { }
        try { _disposeCts.Cancel(); } catch { }
        try { _disposeCts.Dispose(); } catch { }
    }
}
