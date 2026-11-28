using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LuminaControl.Remote.Rgb;

public sealed record RgbStateDto(
    bool Ok,
    bool Connected,
    string DeviceName,
    string DetectedLayout,
    bool EffectiveOff,
    string AutoOffReason,
    RgbConfig Config
);

/// <summary>
/// Координирует RGB-подсветку клавиатуры: пресеты, ручное управление, пробуждение и авто-гашение по экранам.
/// </summary>
public sealed class RgbController : IDisposable
{
    private readonly object _sync = new();
    private readonly string _configPath;
    private readonly RgbConfig _config;
    private readonly string _detectedLayout;
    private Timer? _wakeTimer;

    private bool _pausedByExternalDisplay;
    private bool _pausedByMonitorsOff;
    private long _manualMonitorOffTickMs;
    private bool _lastDisplayExternal;
    private bool _hardwareModeActive;
    private bool _disposed;

    public event Action<RgbStateDto>? StateChanged;

    public RgbController()
    {
        _configPath = RgbPresetStore.ResolveConfigPath();
        _config = RgbPresetStore.Load(_configPath, out _);
        _detectedLayout = LegionProtocol.DetectKeyboardLayout();
    }

    public void InitializeStartup(string displayMode)
    {
        bool isExternal = string.Equals(displayMode, "external", StringComparison.OrdinalIgnoreCase);
        lock (_sync)
        {
            _lastDisplayExternal = isExternal;
            _pausedByExternalDisplay = _config.AutoOffOnExternalDisplay && isExternal;
            _pausedByMonitorsOff = false;
            ApplyEffectiveLocked();
        }
        NotifyStateChanged();
    }

    public RgbStateDto GetStateSnapshot()
    {
        lock (_sync)
        {
            return BuildStateUnsafe();
        }
    }

    public void ToggleOffFromTrayOrPhone()
    {
        lock (_sync)
        {
            if (IsEffectivelyOffUnsafe)
            {
                _config.IsOff = false;
                _pausedByExternalDisplay = false;
                _pausedByMonitorsOff = false;
            }
            else
            {
                _config.IsOff = true;
            }
            _hardwareModeActive = false;
            ApplyEffectiveLocked();
            SaveSafeLocked();
        }
        NotifyStateChanged();
    }

    public void ReapplyFromTray()
    {
        lock (_sync)
        {
            _config.IsOff = false;
            _pausedByExternalDisplay = false;
            _pausedByMonitorsOff = false;
            _hardwareModeActive = false;
            ApplyEffectiveLocked();
            SaveSafeLocked();
        }
        NotifyStateChanged();
    }

    public void SelectPresetById(string presetId)
    {
        lock (_sync)
        {
            if (!ApplyPresetObjectLocked(presetId))
                throw new KeyNotFoundException("Пресет не найден.");
            _pausedByExternalDisplay = false;
            _pausedByMonitorsOff = false;
            _hardwareModeActive = false;
            ApplyEffectiveLocked();
            SaveSafeLocked();
        }
        NotifyStateChanged();
    }

    public void SwitchToHardwareMode()
    {
        lock (_sync)
        {
            _hardwareModeActive = true;
            LegionProtocol.RestoreHardwareMode();
        }
        NotifyStateChanged();
    }

    public void HandleDisplayTopologyChanged(string displayMode)
    {
        bool isExternal = string.Equals(displayMode, "external", StringComparison.OrdinalIgnoreCase);
        bool changed = false;

        lock (_sync)
        {
            if (_disposed) return;

            bool prevExternal = _lastDisplayExternal;
            _lastDisplayExternal = isExternal;

            if (!_config.AutoOffOnExternalDisplay)
            {
                if (_pausedByExternalDisplay)
                {
                    _pausedByExternalDisplay = false;
                    if (!_config.IsOff && !_pausedByMonitorsOff)
                        ApplyEffectiveLocked();
                    changed = true;
                }
            }
            else if (prevExternal != isExternal)
            {
                if (isExternal)
                {
                    _pausedByExternalDisplay = true;
                    if (!_config.IsOff && !_pausedByMonitorsOff)
                    {
                        Logger.Log("RgbController: external display only -> turning off keyboard RGB.");
                        TryTurnOffHardware();
                    }
                    changed = true;
                }
                else if (_pausedByExternalDisplay)
                {
                    _pausedByExternalDisplay = false;
                    if (!_config.IsOff && !_pausedByMonitorsOff && !_hardwareModeActive)
                    {
                        Logger.Log("RgbController: internal display restored -> restoring keyboard RGB.");
                        ApplyEffectiveLocked();
                    }
                    changed = true;
                }
            }
        }

        if (changed)
            NotifyStateChanged();
    }

    public void NotifyMonitorsTurningOff()
    {
        bool changed = false;
        lock (_sync)
        {
            if (_disposed || !_config.AutoOffOnMonitorOff) return;
            _manualMonitorOffTickMs = Environment.TickCount64;
            if (!_pausedByMonitorsOff)
            {
                _pausedByMonitorsOff = true;
                if (!_config.IsOff && !_pausedByExternalDisplay)
                {
                    Logger.Log("RgbController: monitors turning off via command -> turning off keyboard RGB.");
                    TryTurnOffHardware();
                }
                changed = true;
            }
        }

        if (changed)
            NotifyStateChanged();
    }

    public void HandleSystemDisplayPowerChanged(bool displayOn)
    {
        bool changed = false;
        lock (_sync)
        {
            if (_disposed) return;

            if (!displayOn)
            {
                if (_config.AutoOffOnMonitorOff && !_pausedByMonitorsOff)
                {
                    _pausedByMonitorsOff = true;
                    if (!_config.IsOff && !_pausedByExternalDisplay)
                    {
                        Logger.Log("RgbController: OS display power OFF -> turning off keyboard RGB.");
                        TryTurnOffHardware();
                    }
                    changed = true;
                }
            }
            else
            {
                // Ignore spurious ON events right inside the manual DisplayOff handoff window.
                long elapsed = Environment.TickCount64 - _manualMonitorOffTickMs;
                if (_pausedByMonitorsOff && (_manualMonitorOffTickMs == 0 || elapsed > 1500))
                {
                    _pausedByMonitorsOff = false;
                    if (!_config.IsOff && !_pausedByExternalDisplay && !_hardwareModeActive)
                    {
                        Logger.Log("RgbController: OS display power ON -> restoring keyboard RGB.");
                        ApplyEffectiveLocked();
                    }
                    changed = true;
                }
            }
        }

        if (changed)
            NotifyStateChanged();
    }

    public void HandlePowerModeChanged(PowerModes mode, Func<string> getCurrentDisplayMode)
    {
        if (mode == PowerModes.Suspend)
        {
            bool changed = false;
            lock (_sync)
            {
                if (_disposed) return;
                _wakeTimer?.Dispose();
                _wakeTimer = null;
                if (_config.AutoOffOnMonitorOff && !_pausedByMonitorsOff)
                {
                    _pausedByMonitorsOff = true;
                    if (!_config.IsOff && !_pausedByExternalDisplay)
                        TryTurnOffHardware();
                    changed = true;
                }
            }
            if (changed) NotifyStateChanged();
            return;
        }

        if (mode == PowerModes.Resume)
        {
            lock (_sync)
            {
                if (_disposed) return;
                _wakeTimer?.Dispose();
                _wakeTimer = new Timer(_ =>
                {
                    bool restoreChanged = false;
                    string currentDisplay = getCurrentDisplayMode();
                    bool isExternal = string.Equals(currentDisplay, "external", StringComparison.OrdinalIgnoreCase);

                    lock (_sync)
                    {
                        if (_disposed) return;
                        _wakeTimer?.Dispose();
                        _wakeTimer = null;

                        _pausedByMonitorsOff = false;
                        _lastDisplayExternal = isExternal;
                        _pausedByExternalDisplay = _config.AutoOffOnExternalDisplay && isExternal;

                        if (_config.ReapplyOnWake && !IsEffectivelyOffUnsafe && !_hardwareModeActive)
                        {
                            Logger.Log("RgbController: system resumed -> reapplying keyboard RGB.");
                            ApplyEffectiveLocked();
                        }
                        restoreChanged = true;
                    }

                    if (restoreChanged)
                        NotifyStateChanged();
                }, null, 950, Timeout.Infinite);
            }
        }
    }

    public RgbStateDto ApplyFromJson(JsonElement root)
    {
        bool persist = !root.TryGetProperty("persist", out var pEl) || pEl.ValueKind != JsonValueKind.False;

        lock (_sync)
        {
            if (TryGetBool(root, "unifiedMode", out bool unified))
                _config.UnifiedMode = unified;

            if (root.TryGetProperty("unifiedColorHex", out var hexEl) && hexEl.ValueKind == JsonValueKind.String)
            {
                if (RgbColor.TryParseHex(hexEl.GetString(), out RgbColor col))
                    _config.UnifiedColorHex = col.ToHex();
            }

            if (root.TryGetProperty("brightness", out var brEl) && brEl.TryGetInt32(out int br))
                _config.Brightness = Math.Clamp(br, 0, 100);

            if (TryGetBool(root, "isOff", out bool isOff))
                _config.IsOff = isOff;

            if (root.TryGetProperty("keyboardLayout", out var layEl) && layEl.ValueKind == JsonValueKind.String)
                _config.KeyboardLayout = string.Equals(layEl.GetString(), "ANSI", StringComparison.OrdinalIgnoreCase) ? "ANSI" : "ISO";

            if (root.TryGetProperty("activePresetId", out var preEl))
                _config.ActivePresetId = preEl.ValueKind == JsonValueKind.String ? preEl.GetString() : null;

            if (root.TryGetProperty("zoneColors", out var zcEl) && zcEl.ValueKind == JsonValueKind.Object)
            {
                var strZones = new Dictionary<string, string>();
                foreach (var prop in zcEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        strZones[prop.Name] = prop.Value.GetString() ?? "#00A8FF";
                }
                _config.ZoneColors = RgbPresetStore.CloneZoneMap(strZones);
            }

            if (root.TryGetProperty("zoneBrightness", out var zbEl) && zbEl.ValueKind == JsonValueKind.Object)
            {
                var intBright = new Dictionary<string, int>();
                foreach (var prop in zbEl.EnumerateObject())
                {
                    if (prop.Value.TryGetInt32(out int val))
                        intBright[prop.Name] = Math.Clamp(val, 0, 100);
                }
                _config.ZoneBrightness = RgbPresetStore.CloneZoneBrightness(intBright, _config.Brightness);
            }

            if (root.TryGetProperty("keyColors", out var kcEl) && kcEl.ValueKind == JsonValueKind.Object)
            {
                var strKeys = new Dictionary<string, string>();
                foreach (var prop in kcEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        strKeys[prop.Name] = prop.Value.GetString() ?? "";
                }
                _config.KeyColors = RgbPresetStore.CloneKeyColors(strKeys);
            }

            // Explicit user edits or turning on clears temporary auto-pauses.
            if (!_config.IsOff)
            {
                _pausedByExternalDisplay = false;
                _pausedByMonitorsOff = false;
            }
            _hardwareModeActive = false;

            ApplyEffectiveLocked();
            if (persist) SaveSafeLocked();
            var snapshot = BuildStateUnsafe();
            StateChanged?.Invoke(snapshot);
            return snapshot;
        }
    }

    public RgbStateDto SavePresetFromJson(JsonElement root)
    {
        bool asNew = TryGetBool(root, "asNew", out bool n) && n;
        string rawName = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? (nEl.GetString() ?? "").Trim() : "";
        string targetId = root.TryGetProperty("id", out var iEl) && iEl.ValueKind == JsonValueKind.String ? (iEl.GetString() ?? "").Trim() : "";

        lock (_sync)
        {
            LightingPreset? target = null;
            if (!asNew && !string.IsNullOrEmpty(targetId))
                target = _config.Presets.Find(p => p.Id == targetId);

            if (target == null)
            {
                target = new LightingPreset
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Name = string.IsNullOrEmpty(rawName) ? $"Пресет {_config.Presets.Count + 1}" : rawName
                };
                _config.Presets.Add(target);
            }
            else if (!string.IsNullOrEmpty(rawName))
            {
                target.Name = rawName;
            }

            target.UnifiedMode = _config.UnifiedMode;
            target.UnifiedColorHex = _config.UnifiedColorHex;
            target.ZoneColors = RgbPresetStore.CloneZoneMap(_config.ZoneColors);
            target.ZoneBrightness = RgbPresetStore.CloneZoneBrightness(_config.ZoneBrightness, _config.Brightness);
            target.KeyColors = RgbPresetStore.CloneKeyColors(_config.KeyColors);
            target.Brightness = _config.Brightness;
            _config.ActivePresetId = target.Id;

            SaveSafeLocked();
            var snapshot = BuildStateUnsafe();
            StateChanged?.Invoke(snapshot);
            return snapshot;
        }
    }

    public RgbStateDto DeletePreset(string presetId)
    {
        lock (_sync)
        {
            LightingPreset? target = _config.Presets.Find(p => p.Id == presetId);
            if (target != null)
            {
                _config.Presets.Remove(target);
                if (_config.ActivePresetId == presetId)
                    _config.ActivePresetId = _config.Presets.Count > 0 ? _config.Presets[0].Id : null;
                SaveSafeLocked();
            }
            var snapshot = BuildStateUnsafe();
            StateChanged?.Invoke(snapshot);
            return snapshot;
        }
    }

    public RgbStateDto UpdateSettingsFromJson(JsonElement root, string currentDisplayMode)
    {
        lock (_sync)
        {
            if (TryGetBool(root, "reapplyOnWake", out bool rw))
                _config.ReapplyOnWake = rw;

            if (root.TryGetProperty("keyboardLayout", out var lEl) && lEl.ValueKind == JsonValueKind.String)
                _config.KeyboardLayout = string.Equals(lEl.GetString(), "ANSI", StringComparison.OrdinalIgnoreCase) ? "ANSI" : "ISO";

            if (TryGetBool(root, "autoOffOnExternalDisplay", out bool extOff))
            {
                _config.AutoOffOnExternalDisplay = extOff;
                bool isExternal = string.Equals(currentDisplayMode, "external", StringComparison.OrdinalIgnoreCase);
                _lastDisplayExternal = isExternal;
                _pausedByExternalDisplay = extOff && isExternal;
            }

            if (TryGetBool(root, "autoOffOnMonitorOff", out bool monOff))
            {
                _config.AutoOffOnMonitorOff = monOff;
                if (!monOff) _pausedByMonitorsOff = false;
            }

            if (!_hardwareModeActive)
                ApplyEffectiveLocked();
            SaveSafeLocked();

            var snapshot = BuildStateUnsafe();
            StateChanged?.Invoke(snapshot);
            return snapshot;
        }
    }

    public Color GetAccentColor()
    {
        lock (_sync)
        {
            string? hex = _config.UnifiedMode
                ? _config.UnifiedColorHex
                : (_config.ZoneColors.TryGetValue("Keyboard", out string? z) ? z : _config.UnifiedColorHex);
            RgbColor col = RgbPresetStore.ParseOrDefault(hex, new RgbColor(0, 168, 255));
            return Color.FromArgb(col.R, col.G, col.B);
        }
    }

    private bool IsEffectivelyOffUnsafe => _config.IsOff || _pausedByExternalDisplay || _pausedByMonitorsOff;

    private string AutoOffReasonUnsafe =>
        _config.IsOff ? "" :
        _pausedByMonitorsOff ? "monitors" :
        _pausedByExternalDisplay ? "external" : "";

    private RgbStateDto BuildStateUnsafe()
    {
        HidDeviceInfo? hw = HidTransport.FindControlInterface();
        string hwName = hw != null
            ? $"ITE 8258 ({hw.VendorId:X4}:{hw.ProductId:X4})"
            : "ITE 8258 не найден";

        return new RgbStateDto(
            true,
            hw != null,
            hwName,
            _detectedLayout,
            IsEffectivelyOffUnsafe,
            AutoOffReasonUnsafe,
            CloneConfigForDtoUnsafe()
        );
    }

    private RgbConfig CloneConfigForDtoUnsafe() => new()
    {
        UnifiedMode = _config.UnifiedMode,
        UnifiedColorHex = _config.UnifiedColorHex,
        ZoneColors = new Dictionary<string, string>(_config.ZoneColors),
        ZoneBrightness = new Dictionary<string, int>(_config.ZoneBrightness),
        KeyColors = new Dictionary<string, string>(_config.KeyColors, StringComparer.OrdinalIgnoreCase),
        KeyboardLayout = _config.KeyboardLayout,
        Brightness = _config.Brightness,
        IsOff = _config.IsOff,
        ReapplyOnWake = _config.ReapplyOnWake,
        AutoOffOnExternalDisplay = _config.AutoOffOnExternalDisplay,
        AutoOffOnMonitorOff = _config.AutoOffOnMonitorOff,
        ActivePresetId = _config.ActivePresetId,
        Presets = [.. _config.Presets]
    };

    private bool ApplyPresetObjectLocked(string presetId)
    {
        LightingPreset? found = _config.Presets.Find(p => p.Id == presetId);
        if (found == null) return false;

        _config.ActivePresetId = found.Id;
        _config.UnifiedMode = found.UnifiedMode;
        _config.UnifiedColorHex = found.UnifiedColorHex;
        _config.ZoneColors = RgbPresetStore.CloneZoneMap(found.ZoneColors);
        _config.ZoneBrightness = RgbPresetStore.CloneZoneBrightness(found.ZoneBrightness, found.Brightness);
        _config.KeyColors = RgbPresetStore.CloneKeyColors(found.KeyColors);
        _config.Brightness = found.Brightness;
        _config.IsOff = false;
        return true;
    }

    private void ApplyEffectiveLocked()
    {
        if (IsEffectivelyOffUnsafe)
        {
            TryTurnOffHardware();
            return;
        }

        try
        {
            LegionProtocol.ApplyFullState(
                RgbPresetStore.BuildZoneColorMap(_config),
                RgbPresetStore.BuildKeyOverrideMap(_config),
                RgbPresetStore.BuildZoneBrightnessMap(_config),
                _config.Brightness);
        }
        catch (Exception ex)
        {
            Logger.Log($"RgbController: ApplyFullState skipped/failed: {ex.Message}");
        }
    }

    private static void TryTurnOffHardware()
    {
        try
        {
            LegionProtocol.TurnOffAll();
        }
        catch (Exception ex)
        {
            Logger.Log($"RgbController: TurnOffAll skipped/failed: {ex.Message}");
        }
    }

    private void SaveSafeLocked()
    {
        try
        {
            RgbPresetStore.Save(_configPath, _config);
        }
        catch (Exception ex)
        {
            Logger.Log($"RgbController: Save rgb.json failed: {ex.Message}");
        }
    }

    private void NotifyStateChanged()
    {
        RgbStateDto snapshot = GetStateSnapshot();
        StateChanged?.Invoke(snapshot);
    }

    private static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
        return false;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _wakeTimer?.Dispose();
            _wakeTimer = null;
        }
    }
}
