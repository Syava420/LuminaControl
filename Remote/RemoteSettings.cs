using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace LuminaControl.Remote;

public sealed class NetworkAdapterOption
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string IpAddress { get; init; } = string.Empty;
    public int Priority { get; init; }

    public string DisplayLabel => $"{IpAddress} — {Name}";
}

public sealed class RemoteConfig
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 8765;
    public string Token { get; set; } = string.Empty;
    public string ChatToken { get; set; } = string.Empty;
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string PreferredAdapterId { get; set; } = string.Empty;
    public string FinderRoomKey { get; set; } = string.Empty;
    public string FinderAccessCode { get; set; } = string.Empty;
    public string FinderUrl { get; set; } = string.Empty;
    public bool ClipboardSyncEnabled { get; set; } = true;
    public string AdbPath { get; set; } = RemoteSettings.DefaultAdbPath;
    public string AdbTargetIp { get; set; } = RemoteSettings.DefaultAdbTargetIp;
    public bool AdbAutoConnectEnabled { get; set; } = true;
}

public static class RemoteSettings
{
    public const string DefaultAdbPath = @"C:\Android\Sdk\platform-tools\adb.exe";
    public const string DefaultAdbTargetIp = "192.168.0.101";

    private static readonly object FileLock = new();

    public static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuminaControl"
    );

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "remote.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] VirtualKeywords =
    {
        "virtual", "vmware", "virtualbox", "vbox", "hyper-v", "vethernet",
        "wsl", "docker", "loopback", "tap-", "tun", "wireguard", "wintun",
        "openvpn", "nordlynx", "zerotier", "tailscale", "hamachi", "radmin",
        "bluetooth", "wan miniport", "teredo", "isatap", "npcap", "clash",
        "sing-box", "nekoray", "xray", "v2ray"
    };

    public static RemoteConfig Load()
    {
        lock (FileLock)
        {
            RemoteConfig? config = null;
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    config = JsonSerializer.Deserialize<RemoteConfig>(json, JsonOptions);
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"RemoteSettings: failed to load config: {ex.Message}");
            }

            config ??= new RemoteConfig();
            bool dirty = false;

            if (config.Port is < 1024 or > 65535)
            {
                config.Port = 8765;
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(config.Token) || config.Token.Length < 16)
            {
                config.Token = GenerateToken();
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(config.ChatToken) || config.ChatToken.Length < 16 ||
                string.Equals(config.ChatToken, config.Token, StringComparison.Ordinal))
            {
                config.ChatToken = GenerateToken();
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(config.DeviceId) || config.DeviceId.Length < 12)
            {
                config.DeviceId = GenerateToken();
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(config.DeviceName))
            {
                config.DeviceName = "Домашний ПК";
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(config.AdbPath))
            {
                config.AdbPath = DefaultAdbPath;
                dirty = true;
            }

            if (string.IsNullOrWhiteSpace(config.AdbTargetIp))
            {
                config.AdbTargetIp = DefaultAdbTargetIp;
                dirty = true;
            }

            if (dirty || !File.Exists(ConfigPath))
            {
                SaveInternal(config);
            }

            return config;
        }
    }

    public static void Save(RemoteConfig config)
    {
        lock (FileLock)
        {
            SaveInternal(config);
        }
    }

    public static string GenerateToken()
    {
        Span<byte> bytes = stackalloc byte[18];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public static bool IsVirtualOrVpnAdapter(NetworkInterface ni)
    {
        if (ni.OperationalStatus != OperationalStatus.Up)
            return true;
        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
            ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
            return true;
        string combined = $"{ni.Name} {ni.Description}".ToLowerInvariant();
        return VirtualKeywords.Any(k => combined.Contains(k, StringComparison.Ordinal));
    }

    public static List<NetworkAdapterOption> GetLanAdapters()
    {
        var results = new List<NetworkAdapterOption>();

        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (IsVirtualOrVpnAdapter(ni))
                    continue;

                IPInterfaceProperties props;
                try
                {
                    props = ni.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                bool hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !g.Address.Equals(System.Net.IPAddress.Any));

                foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    byte[] b = uni.Address.GetAddressBytes();
                    if (b[0] == 127 || (b[0] == 169 && b[1] == 254))
                        continue;

                    int priority = ComputePriority(ni.NetworkInterfaceType, b, hasGateway);
                    results.Add(new NetworkAdapterOption
                    {
                        Id = ni.Id,
                        Name = ni.Name,
                        IpAddress = uni.Address.ToString(),
                        Priority = priority
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteSettings: GetLanAdapters failed: {ex.Message}");
        }

        return results
            .OrderByDescending(x => x.Priority)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static NetworkAdapterOption? ResolvePreferredAdapter(RemoteConfig config, List<NetworkAdapterOption> adapters)
    {
        if (adapters.Count == 0)
            return null;

        if (!string.IsNullOrEmpty(config.PreferredAdapterId))
        {
            var matched = adapters.FirstOrDefault(a =>
                string.Equals(a.Id, config.PreferredAdapterId, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                return matched;
        }

        return adapters[0];
    }

    private static int ComputePriority(NetworkInterfaceType type, byte[] ip, bool hasGateway)
    {
        int score = 0;
        if (hasGateway) score += 100;

        bool isRfc1918 =
            (ip[0] == 192 && ip[1] == 168) ||
            ip[0] == 10 ||
            (ip[0] == 172 && ip[1] >= 16 && ip[1] <= 31);

        if (ip[0] == 192 && ip[1] == 168) score += 60;
        else if (ip[0] == 10) score += 45;
        else if (isRfc1918) score += 35;

        if (type == NetworkInterfaceType.Ethernet || type == NetworkInterfaceType.GigabitEthernet)
            score += 20;
        else if (type == NetworkInterfaceType.Wireless80211)
            score += 18;

        return score;
    }

    private static void SaveInternal(RemoteConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            string tempPath = ConfigPath + ".tmp";
            string json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteSettings: failed to save config: {ex.Message}");
        }
    }
}
