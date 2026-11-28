using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Threading;
using Microsoft.Win32;

namespace LuminaControl.Remote;

public sealed class RemoteManager : IDisposable
{
    private readonly object _snapshotLock = new();
    private List<MonitorStateDto> _monitorSnapshots = [];
    private bool _linked;
    private Timer? _netRefreshTimer;
    private bool _disposed;

    public RemoteConfig Config { get; }
    public AudioController Audio { get; }
    public PowerController Power { get; }
    public DisplayGammaController DisplayGamma { get; }
    public RemoteServer Server { get; }

    public Action<string, int>? OnRemoteBrightnessRequested { get; set; }
    public Action? OnRefreshMonitorsRequested { get; set; }

    public event Action? StateUpdated;

    public RemoteManager()
    {
        Config = RemoteSettings.Load();
        Audio = new AudioController();
        Power = new PowerController();
        DisplayGamma = new DisplayGammaController();
        Server = new RemoteServer(
            Audio,
            Power,
            DisplayGamma,
            GetMonitorSnapshots,
            GetLinkedSnapshot,
            HandleRemoteBrightness,
            () => OnRefreshMonitorsRequested?.Invoke()
        );

        Server.StatusChanged += () => StateUpdated?.Invoke();

        if (Config.Enabled)
        {
            Server.Start(Config.Port, Config.Token);
        }

        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public void UpdateMonitorsSnapshot(IReadOnlyList<MonitorStateDto> monitors, bool linked, bool broadcastToPhones)
    {
        lock (_snapshotLock)
        {
            _monitorSnapshots = [.. monitors];
            _linked = linked;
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
            Server.Start(Config.Port, Config.Token);
        else
            Server.Stop();

        StateUpdated?.Invoke();
    }

    public string RotateToken()
    {
        Config.Token = RemoteSettings.GenerateToken();
        RemoteSettings.Save(Config);
        Server.UpdateToken(Config.Token);
        StateUpdated?.Invoke();
        return Config.Token;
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

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        ScheduleRecoveryRefresh(800);
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            Logger.Log("RemoteManager: system resumed from sleep, verifying server...");
            DisplayGamma.ReapplyAll();
            ScheduleRecoveryRefresh(1200);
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
                Server.Start(Config.Port, Config.Token);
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
        if (_disposed) return;
        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _netRefreshTimer?.Dispose();
        Server.Dispose();
        Power.Dispose();
        Audio.Dispose();
        DisplayGamma.Dispose();
    }
}
