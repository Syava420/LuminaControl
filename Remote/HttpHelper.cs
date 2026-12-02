using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

internal sealed record ParsedHttpRequest(
    string Method,
    string Path,
    string? Token,
    Dictionary<string, string> Query,
    Dictionary<string, string> Headers,
    byte[] Body,
    bool IsWebSocketUpgrade,
    long ContentLength,
    byte[] InitialBodyBytes
);

internal static class HttpHelper
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<ParsedHttpRequest?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        CancellationToken token = readTimeoutCts.Token;

        byte[] buffer = new byte[8192];
        using var headerMs = new MemoryStream();
        int headerEndIndex = -1;

        while (headerEndIndex < 0)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0) return null;

            headerMs.Write(buffer, 0, read);
            if (headerMs.Length > 32 * 1024)
                return null;

            byte[] current = headerMs.GetBuffer();
            int len = (int)headerMs.Length;
            for (int i = 0; i <= len - 4; i++)
            {
                if (current[i] == '\r' && current[i + 1] == '\n' && current[i + 2] == '\r' && current[i + 3] == '\n')
                {
                    headerEndIndex = i + 4;
                    break;
                }
            }
        }

        byte[] allBytes = headerMs.ToArray();
        string headerText = Encoding.ASCII.GetString(allBytes, 0, headerEndIndex);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        string[] requestLine = lines[0].Split(' ', 3);
        if (requestLine.Length < 2) return null;

        string method = requestLine[0];
        string rawTarget = requestLine[1];
        string path = rawTarget;
        string? queryToken = null;
        var queryDict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        int qIdx = rawTarget.IndexOf('?');
        if (qIdx >= 0)
        {
            path = rawTarget[..qIdx];
            string query = rawTarget[(qIdx + 1)..];
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    string key = Uri.UnescapeDataString(pair[..eq]);
                    string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
                    queryDict[key] = val;
                    if (string.Equals(key, "token", StringComparison.OrdinalIgnoreCase))
                    {
                        queryToken = val;
                    }
                }
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
            {
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }
        }

        long contentLength = 0;
        if (headers.TryGetValue("content-length", out string? clStr))
        {
            long.TryParse(clStr, out contentLength);
            if (contentLength < 0) contentLength = 0;
        }

        bool isStreamingUpload = string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) &&
                                 (string.Equals(path, "/api/drop/upload", StringComparison.Ordinal) ||
                                  string.Equals(path, "/api/wendy/upload", StringComparison.Ordinal) ||
                                  string.Equals(path, "/upload", StringComparison.Ordinal));

        byte[] body = [];
        byte[] initialBodyBytes = [];

        if (isStreamingUpload)
        {
            int leftoverCount = Math.Max(0, allBytes.Length - headerEndIndex);
            if (contentLength > 0 && leftoverCount > 0)
            {
                int take = (int)Math.Min(leftoverCount, contentLength);
                initialBodyBytes = new byte[take];
                Buffer.BlockCopy(allBytes, headerEndIndex, initialBodyBytes, 0, take);
            }
        }
        else if (contentLength > 0)
        {
            int clampedLen = (int)Math.Min(contentLength, 256 * 1024);
            body = new byte[clampedLen];
            int alreadyRead = Math.Min(allBytes.Length - headerEndIndex, clampedLen);
            if (alreadyRead > 0)
                Buffer.BlockCopy(allBytes, headerEndIndex, body, 0, alreadyRead);

            int offset = alreadyRead;
            while (offset < clampedLen)
            {
                int r = await stream.ReadAsync(body.AsMemory(offset, clampedLen - offset), token).ConfigureAwait(false);
                if (r <= 0) break;
                offset += r;
            }
        }

        string? authToken = ExtractToken(queryToken, headers);
        bool isWs = headers.TryGetValue("upgrade", out string? upg) &&
                    string.Equals(upg, "websocket", StringComparison.OrdinalIgnoreCase);

        return new ParsedHttpRequest(method, path, authToken, queryDict, headers, body, isWs, contentLength, initialBodyBytes);
    }

    private static string? ExtractToken(string? queryToken, Dictionary<string, string> headers)
    {
        if (!string.IsNullOrEmpty(queryToken))
            return queryToken;

        if (headers.TryGetValue("x-remote-token", out string? headerTok) && !string.IsNullOrEmpty(headerTok))
            return headerTok;

        if (headers.TryGetValue("authorization", out string? auth) &&
            auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth["Bearer ".Length..].Trim();

        if (headers.TryGetValue("cookie", out string? cookieHeader))
        {
            foreach (string cookie in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                string c = cookie.Trim();
                if (c.StartsWith("lumina_token=", StringComparison.Ordinal))
                    return Uri.UnescapeDataString(c["lumina_token=".Length..]);
            }
        }

        return null;
    }

    public static bool IsTokenValid(string expectedToken, string? candidate)
    {
        if (string.IsNullOrEmpty(expectedToken) || string.IsNullOrEmpty(candidate))
            return false;

        byte[] expected = Encoding.UTF8.GetBytes(expectedToken);
        byte[] actual = Encoding.UTF8.GetBytes(candidate);
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static JsonDocument? ParseJsonBody(byte[] body)
    {
        if (body.Length == 0) return JsonDocument.Parse("{}");
        try { return JsonDocument.Parse(body); }
        catch { return null; }
    }

    public static byte[] ReadEmbeddedResource(string suffix)
    {
        var asm = Assembly.GetExecutingAssembly();
        string? fullName = asm.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (fullName == null) return [];

        using Stream? s = asm.GetManifestResourceStream(fullName);
        if (s == null) return [];
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static Task WriteJsonAsync(NetworkStream stream, int code, string reason, object payload, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        return WriteResponseAsync(stream, code, reason, "application/json; charset=utf-8", bytes, null, ct);
    }

    public static async Task WriteResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        byte[] body,
        string? setCookie,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {statusCode} {reason}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {body.Length}\r\n");
        sb.Append("Cache-Control: no-store\r\n");
        sb.Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(setCookie))
            sb.Append($"Set-Cookie: {setCookie}\r\n");
        sb.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static string BuildAuthGateHtml() => """
<!DOCTYPE html>
<html lang="ru">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
  <title>LuminaControl — Доступ</title>
  <style>
    :root { color-scheme: dark; }
    body {
      margin: 0; min-height: 100dvh; display: grid; place-items: center; padding: 20px;
      background: #121214; color: #F3F4F6;
      font-family: system-ui, -apple-system, Segoe UI, Roboto, sans-serif;
    }
    .card {
      width: 100%; max-width: 380px; background: #1A1D21; border: 1px solid #2A2F35;
      border-radius: 16px; padding: 24px; box-sizing: border-box;
    }
    h1 { margin: 0 0 8px; font-size: 20px; }
    p { margin: 0 0 18px; color: #9CA3AF; font-size: 14px; line-height: 1.45; }
    input {
      width: 100%; box-sizing: border-box; min-height: 48px; padding: 12px 14px;
      border-radius: 12px; border: 1px solid #2A2F35; background: #121214; color: #F3F4F6;
      font-size: 16px; margin-bottom: 12px;
    }
    button {
      width: 100%; min-height: 48px; border: 0; border-radius: 12px;
      background: #6366F1; color: #fff; font-size: 15px; font-weight: 600; cursor: pointer;
    }
  </style>
</head>
<body>
  <form class="card" onsubmit="event.preventDefault(); const t=document.getElementById('tok').value.trim(); if(t){ localStorage.setItem('lumina_token', t); location.href='/?token='+encodeURIComponent(t); }">
    <h1>Нужен токен доступа</h1>
    <p>Отсканируй QR-код в программе LuminaControl на компьютере или введи секретный токен вручную.</p>
    <input id="tok" type="password" placeholder="Вставьте токен..." autocomplete="off" required>
    <button type="submit">Подключиться к ПК</button>
  </form>
  <script>
    const saved = localStorage.getItem('lumina_token');
    if (saved && !location.search.includes('token=')) {
      document.getElementById('tok').value = saved;
    }
  </script>
</body>
</html>
""";
}
