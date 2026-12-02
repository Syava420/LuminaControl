using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

/// <summary>
/// Isolated HTTP endpoints for WendyDrop PC bridge (/api/wendy/*).
/// Uninstall: remove this file + WendyPcBridge.cs and lines marked "// WendyDrop bridge".
/// </summary>
public sealed partial class RemoteServer
{
    public WendyPcBridge WendyBridge { get; } = new();
    public bool IsWendyRoomActive => WendyBridge.IsRoomActive;

    private static bool IsWendyAllowed(RemoteAuthScope scope, string path, string remoteIp)
    {
        if (!path.StartsWith("/api/wendy/", StringComparison.Ordinal)) return false;
        if (scope == RemoteAuthScope.Full) return true;
        return scope == RemoteAuthScope.ChatOnly && IPAddress.TryParse(remoteIp, out var ip) && IPAddress.IsLoopback(ip);
    }

    private async Task<bool> TryHandleWendyGetAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (string.Equals(req.Path, "/api/wendy/state", StringComparison.Ordinal))
        {
            WendyBridge.TouchDiscovery();
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", WendyBridge.GetStateObject(), ct).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(req.Path, "/api/wendy/proxy-file", StringComparison.Ordinal))
        {
            if (!req.Query.TryGetValue("url", out string? url) || string.IsNullOrWhiteSpace(url))
            {
                await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = "missing_url" }, ct).ConfigureAwait(false);
                return true;
            }
            var (ok, bytes, mime) = await WendyBridge.ProxyRemoteFileAsync(url).ConfigureAwait(false);
            if (!ok)
            {
                await HttpHelper.WriteResponseAsync(stream, 404, "Not Found", "application/json; charset=utf-8", "{\"error\":\"not_found\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
                return true;
            }
            await HttpHelper.WriteResponseAsync(stream, 200, "OK", mime, bytes, null, ct).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task TryHandleWendyUploadAsync(NetworkStream stream, ParsedHttpRequest req, string remoteIp, CancellationToken ct)
    {
        RemoteAuthScope scope = ResolveAuthScope(req.Token);
        if (scope == RemoteAuthScope.None)
        {
            await HttpHelper.WriteResponseAsync(stream, 401, "Unauthorized", "application/json; charset=utf-8", "{\"error\":\"unauthorized\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
            return;
        }
        if (!IsWendyAllowed(scope, req.Path, remoteIp))
        {
            await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "application/json; charset=utf-8", "{\"error\":\"forbidden\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
            return;
        }
        if (req.ContentLength < 0)
        {
            await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = "empty_upload" }, ct).ConfigureAwait(false);
            return;
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "lumina_wendy_up");
        Directory.CreateDirectory(tempDir);
        string tempPath = Path.Combine(tempDir, $"{Guid.NewGuid():N}.tmp");
        string safeFileName = "file";
        long writtenBytes;
        await using var boundedInput = new PrefixedBoundedStream(req.InitialBodyBytes, stream, req.ContentLength, ct);
        string? contentType = req.Headers.TryGetValue("content-type", out string? ctHeader) ? ctHeader : null;

        try
        {
            if (MultipartStreamReader.TryExtractBoundary(contentType, out string boundary))
            {
                (_, safeFileName, _, writtenBytes) = await MultipartStreamReader.SaveFilePartAsync(
                    boundedInput,
                    boundary,
                    rawName => (tempPath, SafeFileName(rawName)),
                    (_, _) => { },
                    ct).ConfigureAwait(false);
            }
            else
            {
                string? rawName = req.Headers.TryGetValue("x-filename", out string? xf)
                    ? SafeUnescapeHeader(xf)
                    : (req.Query.TryGetValue("filename", out string? qf) ? qf : "file");
                safeFileName = SafeFileName(rawName);
                await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                {
                    await boundedInput.CopyToAsync(fs, 65536, ct).ConfigureAwait(false);
                }
                writtenBytes = new FileInfo(tempPath).Length;
            }

            await using var readBack = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            var (ok, err) = await WendyBridge.UploadStreamInternalAsync(readBack, safeFileName, writtenBytes).ConfigureAwait(false);
            await HttpHelper.WriteJsonAsync(stream, ok ? 200 : 502, ok ? "OK" : "Bad Gateway", new { ok, error = err }, ct).ConfigureAwait(false);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private async Task<bool> TryHandleWendyPostAsync(NetworkStream stream, string path, JsonElement root, CancellationToken ct)
    {
        switch (path)
        {
            case "/api/wendy/discover":
                WendyBridge.TouchDiscovery();
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;

            case "/api/wendy/nick":
            {
                string nick = WendyBridge.SetNickname(GetString(root, "nick"));
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, nick }, ct).ConfigureAwait(false);
                return true;
            }

            case "/api/wendy/connect":
            {
                string ip = GetString(root, "ip");
                string pin = GetString(root, "pin");
                if (!string.IsNullOrWhiteSpace(ip))
                {
                    int p = GetInt(root, "port", 8080);
                    string name = GetString(root, "name");
                    WendyBridge.ConnectByTarget(ip, p, pin, name);
                }
                else
                {
                    _ = WendyBridge.ConnectByPinAsync(pin);
                }
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;
            }

            case "/api/wendy/disconnect":
                WendyBridge.Disconnect();
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;

            case "/api/wendy/text":
            {
                bool ok = WendyBridge.SendText(GetString(root, "text"));
                await HttpHelper.WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                return true;
            }

            case "/api/wendy/download":
            {
                string id = GetString(root, "id");
                string url = GetString(root, "url");
                string filename = GetString(root, "filename");
                bool force = GetBool(root, "force");
                _ = WendyBridge.DownloadOrOpenAsync(id, url, filename, force);
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;
            }

            case "/api/wendy/delete":
                WendyBridge.DeleteMessage(GetString(root, "id"));
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;

            case "/api/wendy/cancel":
                WendyBridge.CancelTransfer(GetString(root, "id"));
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;

            case "/api/wendy/sound":
                WendyBridge.SetNotificationSound(GetBool(root, "enabled"));
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, soundEnabled = WendyBridge.SoundEnabled }, ct).ConfigureAwait(false);
                return true;

            case "/api/wendy/clear":
                WendyBridge.ClearHistory();
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;

            default:
                return false;
        }
    }

    private static string SafeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "file";
        string cleaned = raw.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) cleaned = cleaned.Replace(c, '_');
        return string.IsNullOrWhiteSpace(cleaned) ? "file" : cleaned;
    }
}
