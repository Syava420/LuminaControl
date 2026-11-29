using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class RemoteServer
{
    private sealed class PendingPairEntry
    {
        public string RequestId { get; init; } = string.Empty;
        public string PollSecret { get; init; } = string.Empty;
        public string ClientId { get; init; } = string.Empty;
        public string DeviceName { get; init; } = string.Empty;
        public string RemoteIp { get; init; } = string.Empty;
        public long ExpiresAtMs { get; init; }
        public string Status { get; set; } = "pending";
        public string Scope { get; set; } = "full";
        public string Token { get; set; } = string.Empty;
    }

    private readonly ConcurrentDictionary<string, PendingPairEntry> _pairRequests = new();
    private string _deviceId = string.Empty;
    private string _deviceName = "Домашний ПК";

    public Func<string, string, string, Task<(bool Approved, string Scope)>>? PairApprovalHandler { get; set; }

    public void UpdateIdentity(string deviceId, string deviceName)
    {
        _deviceId = deviceId;
        _deviceName = string.IsNullOrWhiteSpace(deviceName) ? "Домашний ПК" : deviceName.Trim();
    }

    private async Task<bool> TryHandleUnauthenticatedPublicRouteAsync(
        NetworkStream stream,
        ParsedHttpRequest req,
        string remoteIp,
        CancellationToken ct)
    {
        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/info", StringComparison.Ordinal))
        {
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
            {
                v = 1,
                kind = "pc",
                deviceId = _deviceId,
                deviceName = _deviceName,
                computerName = Environment.MachineName,
                port = ActualPort > 0 ? ActualPort : 8765
            }, ct).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/pair/request", StringComparison.Ordinal))
        {
            await HandlePairRequestPostAsync(stream, req.Body, remoteIp, ct).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(req.Path, "/api/pair/status", StringComparison.Ordinal))
        {
            await HandlePairStatusGetAsync(stream, req, ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task HandlePairRequestPostAsync(NetworkStream stream, byte[] body, string remoteIp, CancellationToken ct)
    {
        PruneExpiredPairRequests();

        using var doc = HttpHelper.ParseJsonBody(body);
        if (doc == null)
        {
            await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = "invalid_json" }, ct).ConfigureAwait(false);
            return;
        }

        var root = doc.RootElement;
        string clientId = GetString(root, "clientId", string.Empty).Trim();
        if (clientId.Length > 64) clientId = clientId[..64];
        string deviceName = GetString(root, "deviceName", "Телефон").Trim();
        if (deviceName.Length > 36) deviceName = deviceName[..36];
        string requestedScope = string.Equals(GetString(root, "requestedScope", "full"), "chatOnly", StringComparison.OrdinalIgnoreCase)
            ? "chatOnly"
            : "full";

        // Reuse existing pending request for the same client/IP to prevent popup spam
        if (!string.IsNullOrEmpty(clientId))
        {
            foreach (var existing in _pairRequests.Values)
            {
                if (existing.Status == "pending" && string.Equals(existing.ClientId, clientId, StringComparison.Ordinal))
                {
                    await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
                    {
                        ok = true,
                        requestId = existing.RequestId,
                        pollSecret = existing.PollSecret,
                        deviceId = _deviceId,
                        deviceName = _deviceName
                    }, ct).ConfigureAwait(false);
                    return;
                }
            }
        }

        if (_pairRequests.Count >= 6)
        {
            await HttpHelper.WriteJsonAsync(stream, 429, "Too Many Requests", new { error = "too_many_requests" }, ct).ConfigureAwait(false);
            return;
        }

        string requestId = Guid.NewGuid().ToString("N")[..16];
        string pollSecret = RemoteSettings.GenerateToken();
        long expiresAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 70_000;

        var entry = new PendingPairEntry
        {
            RequestId = requestId,
            PollSecret = pollSecret,
            ClientId = clientId,
            DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "Телефон" : deviceName,
            RemoteIp = remoteIp,
            ExpiresAtMs = expiresAt,
            Status = "pending",
            Scope = requestedScope
        };
        _pairRequests[requestId] = entry;

        _ = ResolvePairApprovalAsync(entry, requestedScope);

        await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
        {
            ok = true,
            requestId,
            pollSecret,
            deviceId = _deviceId,
            deviceName = _deviceName
        }, ct).ConfigureAwait(false);
    }

    private async Task ResolvePairApprovalAsync(PendingPairEntry entry, string requestedScope)
    {
        try
        {
            if (PairApprovalHandler == null)
            {
                entry.Status = "rejected";
                return;
            }

            var (approved, approvedScope) = await PairApprovalHandler(entry.DeviceName, entry.RemoteIp, requestedScope).ConfigureAwait(false);
            if (!approved)
            {
                entry.Status = "rejected";
                return;
            }

            bool chatOnly = string.Equals(approvedScope, "chatOnly", StringComparison.OrdinalIgnoreCase);
            entry.Scope = chatOnly ? "chatOnly" : "full";
            entry.Token = chatOnly ? _chatToken : _token;
            entry.Status = "approved";
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer.Pair: approval error: {ex.Message}");
            entry.Status = "rejected";
        }
    }

    private async Task HandlePairStatusGetAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        PruneExpiredPairRequests();

        string requestId = req.Query.TryGetValue("requestId", out string? rid) ? rid : string.Empty;
        string secret = req.Query.TryGetValue("secret", out string? sec) ? sec : string.Empty;

        if (string.IsNullOrEmpty(requestId) || !_pairRequests.TryGetValue(requestId, out var entry))
        {
            await HttpHelper.WriteJsonAsync(stream, 404, "Not Found", new { status = "expired" }, ct).ConfigureAwait(false);
            return;
        }

        if (!HttpHelper.IsTokenValid(entry.PollSecret, secret))
        {
            await HttpHelper.WriteJsonAsync(stream, 401, "Unauthorized", new { error = "invalid_secret" }, ct).ConfigureAwait(false);
            return;
        }

        if (entry.Status == "pending")
        {
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { status = "pending" }, ct).ConfigureAwait(false);
            return;
        }

        // One-time handoff: remove immediately so token cannot be replayed from status endpoint
        _pairRequests.TryRemove(requestId, out _);
        if (entry.Status == "approved")
        {
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
            {
                status = "approved",
                deviceId = _deviceId,
                deviceName = _deviceName,
                scope = entry.Scope,
                token = entry.Token
            }, ct).ConfigureAwait(false);
            return;
        }

        await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { status = "rejected" }, ct).ConfigureAwait(false);
    }

    private void PruneExpiredPairRequests()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var kv in _pairRequests)
        {
            if (kv.Value.ExpiresAtMs < now)
            {
                _pairRequests.TryRemove(kv.Key, out _);
            }
        }
    }
}
