using System;
using System.Buffers;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class RemoteServer
{
    private const int DropStreamChunkSize = 1024 * 1024;
    private const long MaxUploadBytes = 128L * 1024 * 1024 * 1024;

    private async Task TryHandleDropUploadAsync(NetworkStream stream, ParsedHttpRequest req, CancellationToken ct)
    {
        if (ResolveAuthScope(req.Token) == RemoteAuthScope.None)
        {
            await HttpHelper.WriteResponseAsync(
                stream, 401, "Unauthorized",
                "application/json; charset=utf-8",
                "{\"error\":\"unauthorized\"}"u8.ToArray(),
                null, ct).ConfigureAwait(false);
            return;
        }

        if (req.ContentLength < 0)
        {
            await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = "empty_upload" }, ct).ConfigureAwait(false);
            return;
        }

        if (req.ContentLength > MaxUploadBytes)
        {
            await HttpHelper.WriteJsonAsync(stream, 413, "Payload Too Large", new { error = "file_too_large" }, ct).ConfigureAwait(false);
            return;
        }

        string uploadId = Guid.NewGuid().ToString("N")[..8];
        string? headerSender = req.Headers.TryGetValue("x-sender", out string? xs)
            ? SafeUnescapeHeader(xs)
            : (req.Query.TryGetValue("sender", out string? qs) ? qs : null);
        string? batchId = req.Headers.TryGetValue("x-batch-id", out string? xb)
            ? SafeUnescapeHeader(xb)
            : (req.Query.TryGetValue("batch", out string? qb) ? qb : null);

        string? contentType = req.Headers.TryGetValue("content-type", out string? ctHeader) ? ctHeader : null;
        await using var boundedInput = new PrefixedBoundedStream(req.InitialBodyBytes, stream, req.ContentLength, ct);

        try
        {
            string tempPartPath;
            string safeFileName;
            string? resolvedSender = headerSender;
            long writtenBytes;

            if (MultipartStreamReader.TryExtractBoundary(contentType, out string boundary))
            {
                (tempPartPath, safeFileName, string? formSender, writtenBytes) =
                    await MultipartStreamReader.SaveFilePartAsync(
                        boundedInput,
                        boundary,
                        rawName => _drop.CreateUploadTarget(rawName),
                        (name, bytes) => _drop.NotifyProgress(uploadId, name, bytes, req.ContentLength),
                        ct).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(resolvedSender) && !string.IsNullOrWhiteSpace(formSender))
                    resolvedSender = formSender;
            }
            else
            {
                string? rawName = req.Headers.TryGetValue("x-filename", out string? xf)
                    ? SafeUnescapeHeader(xf)
                    : (req.Query.TryGetValue("filename", out string? qf) ? qf : null);

                (tempPartPath, safeFileName) = _drop.CreateUploadTarget(rawName);
                try
                {
                    writtenBytes = await SaveRawStreamAsync(
                        boundedInput,
                        tempPartPath,
                        safeFileName,
                        uploadId,
                        req.ContentLength,
                        ct).ConfigureAwait(false);
                }
                catch
                {
                    try { if (File.Exists(tempPartPath)) File.Delete(tempPartPath); } catch { }
                    throw;
                }
            }

            // Drain any trailing closing multipart boundary bytes gracefully so client doesn't get TCP reset
            if (boundedInput.Remaining > 0 && boundedInput.Remaining <= 8192)
            {
                byte[] drainBuf = ArrayPool<byte>.Shared.Rent(4096);
                try
                {
                    while (boundedInput.Remaining > 0)
                    {
                        int d = await boundedInput.ReadAsync(drainBuf.AsMemory(0, 4096), ct).ConfigureAwait(false);
                        if (d <= 0) break;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(drainBuf);
                }
            }

            var item = _drop.CompleteUploadedFile(tempPartPath, safeFileName, writtenBytes, resolvedSender, batchId);
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, item }, ct).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            Logger.Log($"RemoteServer.Drop: invalid upload: {ex.Message}");
            await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = ex.Message }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Logger.Log("RemoteServer.Drop: upload canceled or timed out");
        }
        catch (Exception ex)
        {
            Logger.Log($"RemoteServer.Drop: upload failed: {ex.Message}");
            try { await HttpHelper.WriteJsonAsync(stream, 500, "Internal Server Error", new { error = ex.Message }, ct).ConfigureAwait(false); }
            catch { }
        }
    }

    private static string SafeUnescapeHeader(string raw)
    {
        try { return Uri.UnescapeDataString(raw); }
        catch { return raw; }
    }

    private async Task<long> SaveRawStreamAsync(
        PrefixedBoundedStream input,
        string tempPath,
        string safeName,
        string uploadId,
        long totalLength,
        CancellationToken ct)
    {
        await using var fs = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            DropStreamChunkSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if (totalLength > 0)
            fs.SetLength(totalLength);

        byte[] chunk = ArrayPool<byte>.Shared.Rent(DropStreamChunkSize);
        long totalWritten = 0;
        long lastProgressTick = Environment.TickCount64;

        try
        {
            while (true)
            {
                int read = await input.ReadAsync(chunk.AsMemory(0, DropStreamChunkSize), ct).ConfigureAwait(false);
                if (read <= 0) break;

                await fs.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
                totalWritten += read;

                long now = Environment.TickCount64;
                if (now - lastProgressTick >= 200)
                {
                    lastProgressTick = now;
                    _drop.NotifyProgress(uploadId, safeName, totalWritten, totalLength);
                }
            }

            if (totalWritten != totalLength)
                fs.SetLength(totalWritten);

            await fs.FlushAsync(ct).ConfigureAwait(false);
            _drop.NotifyProgress(uploadId, safeName, totalWritten, totalLength);
            return totalWritten;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private async Task<bool> TryHandleDropGetAsync(NetworkStream stream, ParsedHttpRequest req, RemoteAuthScope scope, CancellationToken ct)
    {
        if (string.Equals(req.Path, "/api/drop/state", StringComparison.Ordinal))
        {
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", _drop.GetState(), ct).ConfigureAwait(false);
            return true;
        }

        if (string.Equals(req.Path, "/api/drop/qr", StringComparison.Ordinal))
        {
            await HandleDropQrRequestAsync(stream, req, scope, ct).ConfigureAwait(false);
            return true;
        }

        const string filePrefix = "/api/drop/files/";
        if (!req.Path.StartsWith(filePrefix, StringComparison.Ordinal))
            return false;

        string id = req.Path[filePrefix.Length..].Trim('/');
        if (string.IsNullOrEmpty(id) || !_drop.TryGetFileInfo(id, out string fullPath, out string fileName, out string mimeType, out bool isImage))
        {
            await HttpHelper.WriteJsonAsync(stream, 404, "Not Found", new { error = "file_not_found" }, ct).ConfigureAwait(false);
            return true;
        }

        await using var fs = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            DropStreamChunkSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        long totalLength = fs.Length;
        bool forceDownload = req.Query.TryGetValue("download", out string? dl) && dl == "1";
        bool inlineAllowed = isImage ||
                             mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ||
                             mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(mimeType, "application/pdf", StringComparison.OrdinalIgnoreCase);
        string dispositionKind = !forceDownload && inlineAllowed ? "inline" : "attachment";
        string asciiName = BuildAsciiFallbackName(fileName);
        string encodedName = Uri.EscapeDataString(fileName);

        long rangeStart = 0;
        long rangeEnd = totalLength > 0 ? totalLength - 1 : -1;
        bool isPartial = false;

        if (req.Headers.TryGetValue("range", out string? rangeHeader) && !string.IsNullOrWhiteSpace(rangeHeader))
        {
            if (!TryParseByteRange(rangeHeader, totalLength, out rangeStart, out rangeEnd))
            {
                string errHeaders =
                    "HTTP/1.1 416 Range Not Satisfiable\r\n" +
                    $"Content-Range: bytes */{totalLength}\r\n" +
                    "Accept-Ranges: bytes\r\n" +
                    "Content-Length: 0\r\n" +
                    "Connection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(errHeaders), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                return true;
            }
            isPartial = true;
        }

        long contentLength = totalLength == 0 ? 0 : (rangeEnd - rangeStart + 1);
        var sb = new StringBuilder();
        sb.Append(isPartial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        sb.Append($"Content-Type: {mimeType}\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        if (isPartial)
            sb.Append($"Content-Range: bytes {rangeStart}-{rangeEnd}/{totalLength}\r\n");
        sb.Append($"Content-Length: {contentLength}\r\n");
        sb.Append($"Content-Disposition: {dispositionKind}; filename=\"{asciiName}\"; filename*=UTF-8''{encodedName}\r\n");
        sb.Append("Cache-Control: private, max-age=60\r\n");
        sb.Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);

        if (contentLength > 0)
        {
            if (rangeStart > 0)
                fs.Seek(rangeStart, SeekOrigin.Begin);

            byte[] buffer = ArrayPool<byte>.Shared.Rent(DropStreamChunkSize);
            long remaining = contentLength;
            try
            {
                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(DropStreamChunkSize, remaining);
                    int read = await fs.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
                    if (read <= 0) break;

                    await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        await stream.FlushAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryHandleDropPostAsync(NetworkStream stream, string path, JsonElement root, CancellationToken ct)
    {
        switch (path)
        {
            case "/api/drop/text":
            {
                string text = GetString(root, "text");
                string sender = GetString(root, "sender", "Телефон");
                string? batchId = root.TryGetProperty("batchId", out var bProp) && bProp.ValueKind == JsonValueKind.String
                    ? bProp.GetString()
                    : null;
                var item = _drop.AddText(text, "phone_to_pc", sender, batchId);
                if (item == null)
                {
                    await HttpHelper.WriteJsonAsync(stream, 400, "Bad Request", new { error = "empty_text" }, ct).ConfigureAwait(false);
                    return true;
                }
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true, item }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/drop/clipboard":
            {
                string itemId = GetString(root, "itemId");
                string text = GetString(root, "text");
                bool ok = !string.IsNullOrWhiteSpace(itemId)
                    ? _drop.TryCopyItemToPcClipboard(itemId)
                    : DropController.TryCopyTextToPcClipboard(text);
                await HttpHelper.WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/drop/open-url":
            {
                string url = GetString(root, "url");
                bool ok = DropController.TryOpenUrlOnPc(url);
                await HttpHelper.WriteJsonAsync(stream, ok ? 200 : 400, ok ? "OK" : "Bad Request", new { ok }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/drop/delete":
            {
                string id = GetString(root, "id");
                bool ok = _drop.DeleteItem(id);
                await HttpHelper.WriteJsonAsync(stream, ok ? 200 : 404, ok ? "OK" : "Not Found", new { ok }, ct).ConfigureAwait(false);
                return true;
            }
            case "/api/drop/clear":
            {
                _drop.ClearItems();
                await HttpHelper.WriteJsonAsync(stream, 200, "OK", new { ok = true }, ct).ConfigureAwait(false);
                return true;
            }
            default:
                return false;
        }
    }

    private static bool TryParseByteRange(string header, long totalLength, out long start, out long end)
    {
        start = 0;
        end = 0;
        if (totalLength <= 0) return false;

        string trimmed = header.Trim();
        if (!trimmed.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
            return false;

        string spec = trimmed["bytes=".Length..].Trim();
        int comma = spec.IndexOf(',');
        if (comma >= 0) spec = spec[..comma].Trim();

        int dash = spec.IndexOf('-');
        if (dash < 0) return false;

        string startPart = spec[..dash].Trim();
        string endPart = spec[(dash + 1)..].Trim();

        if (string.IsNullOrEmpty(startPart))
        {
            if (!long.TryParse(endPart, out long suffix) || suffix <= 0)
                return false;
            start = Math.Max(0, totalLength - suffix);
            end = totalLength - 1;
            return true;
        }

        if (!long.TryParse(startPart, out start) || start < 0 || start >= totalLength)
            return false;

        if (string.IsNullOrEmpty(endPart))
        {
            end = totalLength - 1;
            return true;
        }

        if (!long.TryParse(endPart, out end) || end < start)
            return false;

        if (end >= totalLength)
            end = totalLength - 1;

        return true;
    }

    private static string BuildAsciiFallbackName(string fileName)
    {
        var sb = new StringBuilder(fileName.Length);
        foreach (char c in fileName)
        {
            if (c >= 0x20 && c <= 0x7E && c != '"' && c != '\\' && c != ';')
                sb.Append(c);
            else if (c != '"' && c != '\\')
                sb.Append('_');
        }
        return sb.Length > 0 ? sb.ToString() : "file";
    }

    private async Task HandleDropQrRequestAsync(NetworkStream stream, ParsedHttpRequest req, RemoteAuthScope scope, CancellationToken ct)
    {
        string mode = req.Query.TryGetValue("mode", out string? m) && string.Equals(m, "full", StringComparison.OrdinalIgnoreCase)
            ? "full"
            : "chat";

        if (mode == "full" && scope != RemoteAuthScope.Full)
        {
            await HttpHelper.WriteResponseAsync(stream, 403, "Forbidden", "application/json; charset=utf-8", "{\"error\":\"chat_only_token\"}"u8.ToArray(), null, ct).ConfigureAwait(false);
            return;
        }

        string baseOrigin = ResolveQrBaseOrigin(req);
        if (req.Query.TryGetValue("fileId", out string? fileId) && !string.IsNullOrWhiteSpace(fileId))
        {
            if (!_drop.TryGetFileInfo(fileId.Trim(), out _, out _, out _, out _))
            {
                await HttpHelper.WriteJsonAsync(stream, 404, "Not Found", new { error = "file_not_found" }, ct).ConfigureAwait(false);
                return;
            }
            string fileUrl = $"{baseOrigin}/api/drop/files/{Uri.EscapeDataString(fileId.Trim())}?download=1&token={Uri.EscapeDataString(_chatToken)}";
            await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
            {
                ok = true,
                mode = "file",
                url = fileUrl,
                qrDataUrl = QrSvgHelper.BuildPngDataUrl(fileUrl)
            }, ct).ConfigureAwait(false);
            return;
        }

        string selectedToken = mode == "full" ? _token : _chatToken;
        string url = $"{baseOrigin}/?token={Uri.EscapeDataString(selectedToken)}";
        await HttpHelper.WriteJsonAsync(stream, 200, "OK", new
        {
            ok = true,
            mode,
            url,
            qrDataUrl = QrSvgHelper.BuildPngDataUrl(url)
        }, ct).ConfigureAwait(false);
    }

    private string ResolveQrBaseOrigin(ParsedHttpRequest req)
    {
        if (req.Headers.TryGetValue("host", out string? host) && !string.IsNullOrWhiteSpace(host))
        {
            string trimmed = host.Trim();
            if (!trimmed.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) &&
                !trimmed.StartsWith("[::1]", StringComparison.OrdinalIgnoreCase))
            {
                return $"http://{trimmed}";
            }
        }

        var adapters = RemoteSettings.GetLanAdapters();
        string ip = adapters.Count > 0 ? adapters[0].IpAddress : "127.0.0.1";
        int port = ActualPort > 0 ? ActualPort : 8765;
        return $"http://{ip}:{port}";
    }
}
