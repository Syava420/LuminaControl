using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

/// <summary>
/// Лёгкий UDP-ответчик обнаружения ПК в локальной сети (без передачи секретных токенов).
/// </summary>
public sealed class LanDiscoveryService : IDisposable
{
    public const int DiscoveryPort = 48766;
    private const string ProbeMagic = "LUMINA_DISCOVER_V1";

    private readonly Func<(string DeviceId, string DeviceName, int HttpPort)> _infoProvider;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public LanDiscoveryService(Func<(string DeviceId, string DeviceName, int HttpPort)> infoProvider)
    {
        _infoProvider = infoProvider;
    }

    public void Start()
    {
        if (_disposed || _udp != null) return;
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            udp.EnableBroadcast = true;

            _udp = udp;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => ListenLoopAsync(udp, _cts.Token));
            Logger.Log($"LanDiscoveryService: listening UDP port {DiscoveryPort}");
        }
        catch (Exception ex)
        {
            Logger.Log($"LanDiscoveryService: failed to start UDP {DiscoveryPort}: {ex.Message}");
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Close(); } catch { }
        try { _udp?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _udp = null;
        _cts = null;
    }

    private async Task ListenLoopAsync(UdpClient udp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length == 0 || result.Buffer.Length > 512)
                    continue;

                string text = Encoding.UTF8.GetString(result.Buffer).Trim();
                if (!text.StartsWith(ProbeMagic, StringComparison.Ordinal))
                    continue;

                var (deviceId, deviceName, httpPort) = _infoProvider();
                if (httpPort <= 0)
                    continue;

                string json = JsonSerializer.Serialize(new
                {
                    v = 1,
                    kind = "pc",
                    deviceId,
                    deviceName,
                    port = httpPort,
                    discoveryPort = DiscoveryPort
                });
                byte[] reply = Encoding.UTF8.GetBytes(json);
                await udp.SendAsync(reply, result.RemoteEndPoint, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.Log($"LanDiscoveryService: loop error: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
