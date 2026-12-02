using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using LuminaControl.Remote.Rgb;
using Microsoft.Win32;

namespace LuminaControl.Remote;

public sealed class RemoteManager : IDisposable
{
    private readonly object _snapshotLock = new();
    private List<MonitorStateDto> _monitorSnapshots = [];
    private bool _linked;
    private Timer? _netRefreshTimer;
    private Timer? _topologyRefreshTimer;
    private int _topologyMismatchRetries;
    private bool _disposed;

    private const int MaxTopologyMismatchRetries = 3;
    private static readonly int[] MismatchRetryDelaysMs = [2000, 3500, 5000];

    public RemoteConfig Config { get; }
    public AudioController Audio { get; }
    public PowerController Power { get; }
    public DisplayGammaController DisplayGamma { get; }
    public RgbController Rgb { get; }
    public DropController Drop { get; }
    public AdbWifiController Adb { get; }
    public RemoteServer Server { get; }
    public PhoneFinderController Finder { get; }
    public ClipboardSyncController ClipboardSync { get; }
    private readonly LanDiscoveryService _discovery;

    public Action<string, int>? OnRemoteBrightnessRequested { get; set; }
    public Action? OnRefreshMonitorsRequested { get; set; }

    public event Action? StateUpdated;

    public RemoteManager()
    {
        Config = RemoteSettings.Load();
        Audio = new AudioController();
        Power = new PowerController();
        DisplayGamma = new DisplayGammaController();
        Rgb = new RgbController();
        Drop = new DropController();
        Adb = new AdbWifiController(Config);
        Server = new RemoteServer(
            Audio,
            Power,
            DisplayGamma,
            Rgb,
            Drop,
            Adb,
            GetMonitorSnapshots,
            GetLinkedSnapshot,
            HandleRemoteBrightness,
            () => OnRefreshMonitorsRequested?.Invoke()
        );

        Server.UpdateIdentity(Config.DeviceId, Config.DeviceName);
        Finder = new PhoneFinderController(this);
        Server.OnFinderRegister = Finder.RegisterFromPhone;
        ClipboardSync = new ClipboardSyncController(
            () => Config.ClipboardSyncEnabled,
            text => Server.BroadcastClipboard(text)
        );
        Server.OnClipboardFromPhone = text => ClipboardSync.ApplyFromPhone(text);
        Server.PairApprovalHandler = (clientName, remoteIp, scope) =>
            PairApprovalWindow.RequestApprovalAsync(clientName, remoteIp, scope);
        Server.StatusChanged += () => StateUpdated?.Invoke();

        _discovery = new LanDiscoveryService(() =>
            (Config.DeviceId, Config.DeviceName, Server.ActualPort > 0 ? Server.ActualPort : Config.Port));

        if (Config.Enabled)
        {
            if (Server.Start(Config.Port, Config.Token, Config.ChatToken))
            {
                _discovery.Start();
            }
        }

        _ = Task.Run(() => Rgb.InitializeStartup(DisplayTopologyController.GetDisplayModeState().Mode));

        PowerController.DisplaysTurningOff += OnDisplaysTurningOff;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    public void UpdateMonitorsSnapshot(IReadOnlyList<MonitorStateDto> monitors, bool linked, bool broadcastToPhones)
    {
        int attachedScreens = DisplayTopologyController.GetDisplayModeState().ScreenCount;
        int retryDelayToSchedule = -1;

        lock (_snapshotLock)
        {
            _monitorSnapshots = [.. monitors];
            _linked = linked;

            if (monitors.Count >= attachedScreens)
            {
                _topologyMismatchRetries = 0;
            }
            else if (!_disposed && _topologyMismatchRetries < MaxTopologyMismatchRetries)
            {
                retryDelayToSchedule = MismatchRetryDelaysMs[_topologyMismatchRetries];
                _topologyMismatchRetries++;
                Logger.Log($"RemoteManager: {attachedScreens} screen(s) attached but {monitors.Count} discovered; scheduling retry {_topologyMismatchRetries}/{MaxTopologyMismatchRetries} in {retryDelayToSchedule}ms.");
            }
        }

        if (retryDelayToSchedule > 0)
        {
            ScheduleTopologyRefresh(retryDelayToSchedule, overwriteExisting: false);
        }

        if (broadcastToPhones)
        {
            Server.BroadcastBrightnessState();
        }
    }

    public void SetEnabled(bool enabled)
    {
        Config.Enabled = enabled;
        RemoteSettings.Save(Config);

        if (enabled)
        {
            if (Server.Start(Config.Port, Config.Token, Config.ChatToken))
                _discovery.Start();
        }
        else
        {
            _discovery.Stop();
            Server.Stop();
        }

        StateUpdated?.Invoke();
    }

    public string RotateToken()
    {
        Config.Token = RemoteSettings.GenerateToken();
        RemoteSettings.Save(Config);
        Server.UpdateToken(Config.Token, Config.ChatToken);
        StateUpdated?.Invoke();
        return Config.Token;
    }

    public string RotateChatToken()
    {
        Config.ChatToken = RemoteSettings.GenerateToken();
        RemoteSettings.Save(Config);
        Server.UpdateToken(Config.Token, Config.ChatToken);
        StateUpdated?.Invoke();
        return Config.ChatToken;
    }

    public void SetPreferredAdapter(string adapterId)
    {
        Config.PreferredAdapterId = adapterId;
        RemoteSettings.Save(Config);
        StateUpdated?.Invoke();
    }

    public string BuildConnectionUrl(string ipAddress)
    {
        int port = Server.IsRunning && Server.ActualPort > 0 ? Server.ActualPort : Config.Port;
        return $"http://{ipAddress}:{port}/?token={Uri.EscapeDataString(Config.Token)}";
    }

    public string BuildChatUrl(string ipAddress)
    {
        int port = Server.IsRunning && Server.ActualPort > 0 ? Server.ActualPort : Config.Port;
        return $"http://{ipAddress}:{port}/?token={Uri.EscapeDataString(Config.ChatToken)}";
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        ScheduleRecoveryRefresh(800);
        Adb.ScheduleAutoConnect("network_changed");
    }

    private void OnDisplaysTurningOff()
    {
        Rgb.NotifyMonitorsTurningOff();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        Rgb.HandlePowerModeChanged(e.Mode, () => DisplayTopologyController.GetDisplayModeState().Mode);
        if (e.Mode == PowerModes.Resume)
        {
            Logger.Log("RemoteManager: system resumed from sleep, verifying server and monitors...");
            ScreenMirrorController.InvalidateDisplayCache();
            DisplayGamma.ReapplyAll();
            Interlocked.Exchange(ref _topologyMismatchRetries, 0);
            ScheduleRecoveryRefresh(1200);
            ScheduleTopologyRefresh(1800, overwriteExisting: true);
            Adb.ScheduleAutoConnect("system_resume");
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Logger.Log("RemoteManager: display settings changed, scheduling monitor refresh...");
        ScreenMirrorController.InvalidateDisplayCache();
        lock (_snapshotLock)
        {
            _topologyMismatchRetries = 0;
        }
        ScheduleTopologyRefresh(800, overwriteExisting: true);
    }

    private void ScheduleTopologyRefresh(int delayMs, bool overwriteExisting)
    {
        lock (_snapshotLock)
        {
            if (_disposed) return;
            if (!overwriteExisting && _topologyRefreshTimer != null) return;

            _topologyRefreshTimer?.Dispose();
            _topologyRefreshTimer = new Timer(_ =>
            {
                lock (_snapshotLock)
                {
                    if (_disposed) return;
                    _topologyRefreshTimer?.Dispose();
                    _topologyRefreshTimer = null;
                }
                DisplayGamma.ReapplyAll();
                Rgb.HandleDisplayTopologyChanged(DisplayTopologyController.GetDisplayModeState().Mode);
                OnRefreshMonitorsRequested?.Invoke();
                Server.BroadcastScreenDisplays();
                StateUpdated?.Invoke();
            }, null, delayMs, Timeout.Infinite);
        }
    }

    private void ScheduleRecoveryRefresh(int delayMs)
    {
        if (_disposed) return;
        _netRefreshTimer?.Dispose();
        _netRefreshTimer = new Timer(_ =>
        {
            if (_disposed) return;
            if (Config.Enabled && !Server.IsRunning)
            {
                Server.Start(Config.Port, Config.Token, Config.ChatToken);
            }
            StateUpdated?.Invoke();
        }, null, delayMs, Timeout.Infinite);
    }

    private IReadOnlyList<MonitorStateDto> GetMonitorSnapshots()
    {
        lock (_snapshotLock)
        {
            return [.. _monitorSnapshots];
        }
    }

    private bool GetLinkedSnapshot()
    {
        lock (_snapshotLock)
        {
            return _linked;
        }
    }

    private void HandleRemoteBrightness(string id, int value)
    {
        OnRemoteBrightnessRequested?.Invoke(id, value);
    }

    public void Dispose()
    {
        lock (_snapshotLock)
        {
            if (_disposed) return;
            _disposed = true;
            _topologyRefreshTimer?.Dispose();
            _topologyRefreshTimer = null;
        }
        PowerController.DisplaysTurningOff -= OnDisplaysTurningOff;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _netRefreshTimer?.Dispose();
        _discovery.Dispose();
        ClipboardSync.Dispose();
        Finder.Dispose();
        Adb.Dispose();
        Server.Dispose();
        Rgb.Dispose();
        Power.Dispose();
        Audio.Dispose();
        DisplayGamma.Dispose();
    }
}
