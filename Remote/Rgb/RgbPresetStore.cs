using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuminaControl.Remote.Rgb;

public sealed class LightingPreset
{
    [JsonPropertyName("Id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("Name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("UnifiedMode")] public bool UnifiedMode { get; set; }
    [JsonPropertyName("UnifiedColorHex")] public string UnifiedColorHex { get; set; } = "#00A8FF";
    [JsonPropertyName("ZoneColors")] public Dictionary<string, string> ZoneColors { get; set; } = new();
    [JsonPropertyName("ZoneBrightness")] public Dictionary<string, int> ZoneBrightness { get; set; } = new();
    [JsonPropertyName("KeyColors")] public Dictionary<string, string> KeyColors { get; set; } = new();
    [JsonPropertyName("Brightness")] public int Brightness { get; set; } = 85;
}

public sealed class RgbConfig
{
    [JsonPropertyName("UnifiedMode")] public bool UnifiedMode { get; set; } = true;
    [JsonPropertyName("UnifiedColorHex")] public string UnifiedColorHex { get; set; } = "#00A8FF";
    [JsonPropertyName("ZoneColors")] public Dictionary<string, string> ZoneColors { get; set; } = new();
    [JsonPropertyName("ZoneBrightness")] public Dictionary<string, int> ZoneBrightness { get; set; } = new();
    [JsonPropertyName("KeyColors")] public Dictionary<string, string> KeyColors { get; set; } = new();
    [JsonPropertyName("KeyboardLayout")] public string KeyboardLayout { get; set; } = "ISO";
    [JsonPropertyName("Brightness")] public int Brightness { get; set; } = 85;
    [JsonPropertyName("IsOff")] public bool IsOff { get; set; }
    [JsonPropertyName("ReapplyOnWake")] public bool ReapplyOnWake { get; set; } = true;
    [JsonPropertyName("AutoOffOnExternalDisplay")] public bool AutoOffOnExternalDisplay { get; set; } = true;
    [JsonPropertyName("AutoOffOnMonitorOff")] public bool AutoOffOnMonitorOff { get; set; } = true;
    [JsonPropertyName("ActivePresetId")] public string? ActivePresetId { get; set; }
    [JsonPropertyName("Presets")] public List<LightingPreset> Presets { get; set; } = [];
}

/// <summary>
/// Загрузка, нормализация и атомарное сохранение конфигурации RGB-подсветки в %AppData%\LuminaControl\rgb.json.
/// </summary>
public static class RgbPresetStore
{
    private static readonly string[] ZoneKeys = ["Keyboard", "Logo", "Vents", "NeonStrip"];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ResolveConfigPath()
    {
        string appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LuminaControl");
        Directory.CreateDirectory(appData);
        return Path.Combine(appData, "rgb.json");
    }

    public static RgbConfig CreateDefaultConfig()
    {
        var wasdKeys = new Dictionary<string, string>
        {
            ["43"] = "#FF3B5C", ["6D"] = "#FF3B5C", ["6E"] = "#FF3B5C", ["58"] = "#FF3B5C",
            ["9C"] = "#00D4FF", ["9D"] = "#00D4FF", ["9E"] = "#00D4FF",
            ["9F"] = "#00D4FF", ["A0"] = "#00D4FF", ["A1"] = "#00D4FF",
            ["01"] = "#FF7A1A"
        };

        var presets = new List<LightingPreset>
        {
            MakeUnifiedPreset("legion-blue", "Легион Синий", "#00A8FF", 85),
            MakeUnifiedPreset("warm-white", "Тёплый белый", "#FFE4C4", 75),
            MakeUnifiedPreset("emerald", "Изумруд", "#18D98A", 80),
            new()
            {
                Id = "cyber-zone",
                Name = "Кибер-пурпур",
                UnifiedMode = false,
                UnifiedColorHex = "#FF3B9A",
                Brightness = 85,
                ZoneColors = new Dictionary<string, string>
                {
                    ["Keyboard"] = "#FF3B9A",
                    ["Logo"] = "#00D4FF",
                    ["Vents"] = "#8A3FFC",
                    ["NeonStrip"] = "#00D4FF"
                },
                ZoneBrightness = CloneZoneBrightness(null, 85),
                KeyColors = new()
            },
            new()
            {
                Id = "wasd-accent",
                Name = "Игровой WASD",
                UnifiedMode = false,
                UnifiedColorHex = "#CFE6FF",
                Brightness = 85,
                ZoneColors = new Dictionary<string, string>
                {
                    ["Keyboard"] = "#CFE6FF",
                    ["Logo"] = "#00D4FF",
                    ["Vents"] = "#00A8FF",
                    ["NeonStrip"] = "#FF3B5C"
                },
                ZoneBrightness = CloneZoneBrightness(null, 85),
                KeyColors = wasdKeys
            },
            MakeUnifiedPreset("night-dim", "Ночной тихий", "#FF6B2B", 30)
        };

        return new RgbConfig
        {
            UnifiedMode = true,
            UnifiedColorHex = "#00A8FF",
            ZoneColors = CloneZoneMap(presets[0].ZoneColors),
            ZoneBrightness = CloneZoneBrightness(null, 85),
            KeyColors = new(),
            KeyboardLayout = "ISO",
            Brightness = 85,
            IsOff = false,
            ReapplyOnWake = true,
            AutoOffOnExternalDisplay = true,
            AutoOffOnMonitorOff = true,
            ActivePresetId = presets[0].Id,
            Presets = presets
        };
    }

    public static LightingPreset MakeUnifiedPreset(string id, string name, string hex, int brightness) => new()
    {
        Id = id,
        Name = name,
        UnifiedMode = true,
        UnifiedColorHex = hex,
        Brightness = brightness,
        ZoneColors = new Dictionary<string, string>
        {
            ["Keyboard"] = hex,
            ["Logo"] = hex,
            ["Vents"] = hex,
            ["NeonStrip"] = hex
        },
        ZoneBrightness = CloneZoneBrightness(null, brightness),
        KeyColors = new()
    };

    public static RgbConfig Load(string path, out string? loadWarning)
    {
        loadWarning = null;
        if (!File.Exists(path))
        {
            RgbConfig defaults = CreateDefaultConfig();
            defaults.KeyboardLayout = LegionProtocol.DetectKeyboardLayout();
            Save(path, defaults);
            return defaults;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            RgbConfig? cfg = JsonSerializer.Deserialize<RgbConfig>(json, JsonOptions);
            if (cfg == null)
                throw new InvalidDataException("Файл настроек RGB пуст.");
            NormalizeConfig(cfg);
            return cfg;
        }
        catch (Exception ex)
        {
            loadWarning = $"Файл rgb.json повреждён ({ex.Message}), загружены значения по умолчанию.";
            Logger.Log($"RgbPresetStore: {loadWarning}");
            return CreateDefaultConfig();
        }
    }

    public static void Save(string path, RgbConfig config)
    {
        NormalizeConfig(config);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(config, JsonOptions);
        string tmpPath = path + ".tmp";
        File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
        if (File.Exists(path))
            File.Replace(tmpPath, path, null);
        else
            File.Move(tmpPath, path);
    }

    public static Dictionary<LightingZone, RgbColor> BuildZoneColorMap(RgbConfig config)
    {
        var result = new Dictionary<LightingZone, RgbColor>();
        if (config.UnifiedMode)
        {
            RgbColor unified = ParseOrDefault(config.UnifiedColorHex, new RgbColor(0, 168, 255));
            result[LightingZone.Keyboard] = unified;
            result[LightingZone.Logo] = unified;
            result[LightingZone.Vents] = unified;
            result[LightingZone.NeonStrip] = unified;
            return result;
        }

        result[LightingZone.Keyboard] = ParseZone(config.ZoneColors, "Keyboard", config.UnifiedColorHex);
        result[LightingZone.Logo] = ParseZone(config.ZoneColors, "Logo", config.UnifiedColorHex);
        result[LightingZone.Vents] = ParseZone(config.ZoneColors, "Vents", config.UnifiedColorHex);
        result[LightingZone.NeonStrip] = ParseZone(config.ZoneColors, "NeonStrip", config.UnifiedColorHex);
        return result;
    }

    public static Dictionary<LightingZone, int> BuildZoneBrightnessMap(RgbConfig config)
    {
        var result = new Dictionary<LightingZone, int>();
        int fb = Math.Clamp(config.Brightness, 0, 100);
        if (config.UnifiedMode)
        {
            result[LightingZone.Keyboard] = fb;
            result[LightingZone.Logo] = fb;
            result[LightingZone.Vents] = fb;
            result[LightingZone.NeonStrip] = fb;
            return result;
        }

        result[LightingZone.Keyboard] = ParseZoneBrightness(config.ZoneBrightness, "Keyboard", fb);
        result[LightingZone.Logo] = ParseZoneBrightness(config.ZoneBrightness, "Logo", fb);
        result[LightingZone.Vents] = ParseZoneBrightness(config.ZoneBrightness, "Vents", fb);
        result[LightingZone.NeonStrip] = ParseZoneBrightness(config.ZoneBrightness, "NeonStrip", fb);
        return result;
    }

    public static Dictionary<byte, RgbColor> BuildKeyOverrideMap(RgbConfig? config)
    {
        var map = new Dictionary<byte, RgbColor>();
        if (config == null || config.UnifiedMode || config.KeyColors == null)
            return map;

        foreach (KeyValuePair<string, string> kvp in config.KeyColors)
        {
            if (TryParseLedKey(kvp.Key, out byte ledId) && RgbColor.TryParseHex(kvp.Value, out RgbColor col))
                map[ledId] = col;
        }
        return map;
    }

    public static Dictionary<string, int> CloneZoneBrightness(IDictionary<string, int>? src, int fallbackBrightness)
    {
        int fb = Math.Clamp(fallbackBrightness, 0, 100);
        var copy = new Dictionary<string, int>();
        foreach (string key in ZoneKeys)
        {
            int val = src != null && src.TryGetValue(key, out int raw) ? Math.Clamp(raw, 0, 100) : fb;
            copy[key] = val;
        }
        return copy;
    }

    public static Dictionary<string, string> CloneZoneMap(IDictionary<string, string>? src)
    {
        var copy = new Dictionary<string, string>();
        foreach (string key in ZoneKeys)
        {
            string? val = src != null && src.TryGetValue(key, out string? raw) ? raw : null;
            copy[key] = string.IsNullOrWhiteSpace(val) ? "#00A8FF" : val;
        }
        return copy;
    }

    public static Dictionary<string, string> CloneKeyColors(IDictionary<string, string>? src)
    {
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (src == null) return copy;

        foreach (KeyValuePair<string, string> kvp in src)
        {
            if (TryParseLedKey(kvp.Key, out byte ledId) && RgbColor.TryParseHex(kvp.Value, out RgbColor parsed))
                copy[ledId.ToString("X2")] = parsed.ToHex();
        }
        return copy;
    }

    public static RgbColor ParseOrDefault(string? hex, RgbColor fallback) =>
        RgbColor.TryParseHex(hex, out RgbColor parsed) ? parsed : fallback;

    private static int ParseZoneBrightness(IDictionary<string, int>? map, string key, int fallback) =>
        map != null && map.TryGetValue(key, out int val) ? Math.Clamp(val, 0, 100) : fallback;

    private static RgbColor ParseZone(IDictionary<string, string>? map, string key, string fallbackHex) =>
        map != null && map.TryGetValue(key, out string? raw)
            ? ParseOrDefault(raw, new RgbColor(0, 168, 255))
            : ParseOrDefault(fallbackHex, new RgbColor(0, 168, 255));

    private static bool TryParseLedKey(string? raw, out byte ledId)
    {
        ledId = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string cleaned = raw.Trim();
        if (cleaned.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[2..];

        return byte.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ledId);
    }

    private static void NormalizeConfig(RgbConfig cfg)
    {
        if (string.IsNullOrWhiteSpace(cfg.UnifiedColorHex))
            cfg.UnifiedColorHex = "#00A8FF";
        cfg.KeyboardLayout = string.Equals(cfg.KeyboardLayout, "ANSI", StringComparison.OrdinalIgnoreCase) ? "ANSI" : "ISO";
        cfg.Brightness = Math.Clamp(cfg.Brightness, 0, 100);
        cfg.ZoneColors = CloneZoneMap(cfg.ZoneColors);
        cfg.ZoneBrightness = CloneZoneBrightness(cfg.ZoneBrightness, cfg.Brightness);
        cfg.KeyColors = CloneKeyColors(cfg.KeyColors);
        if (cfg.Presets == null || cfg.Presets.Count == 0)
            cfg.Presets = CreateDefaultConfig().Presets;

        foreach (LightingPreset p in cfg.Presets)
        {
            if (string.IsNullOrWhiteSpace(p.Id))
                p.Id = Guid.NewGuid().ToString("N")[..8];
            if (string.IsNullOrWhiteSpace(p.Name))
                p.Name = "Пресет";
            if (string.IsNullOrWhiteSpace(p.UnifiedColorHex))
                p.UnifiedColorHex = "#00A8FF";
            p.Brightness = Math.Clamp(p.Brightness, 0, 100);
            p.ZoneColors = CloneZoneMap(p.ZoneColors);
            p.ZoneBrightness = CloneZoneBrightness(p.ZoneBrightness, p.Brightness);
            p.KeyColors = CloneKeyColors(p.KeyColors);
        }
    }
}
