using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

internal sealed class PrefixedBoundedStream : Stream
{
    private readonly byte[] _prefix;
    private readonly Stream _inner;
    private readonly long _totalLength;
    private readonly CancellationTokenSource _idleCts;
    private int _prefixOffset;
    private long _totalRead;

    public PrefixedBoundedStream(byte[] prefix, Stream inner, long totalLength, CancellationToken outerCt)
    {
        _prefix = prefix;
        _inner = inner;
        _totalLength = totalLength;
        _idleCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
    }

    public long Remaining => Math.Max(0, _totalLength - _totalRead);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => _totalLength;
    public override long Position { get => _totalRead; set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        long rem = Remaining;
        if (rem <= 0 || buffer.Length == 0)
            return 0;

        int maxCopy = (int)Math.Min(buffer.Length, rem);

        if (_prefixOffset < _prefix.Length)
        {
            int fromPrefix = Math.Min(maxCopy, _prefix.Length - _prefixOffset);
            _prefix.AsMemory(_prefixOffset, fromPrefix).CopyTo(buffer[..fromPrefix]);
            _prefixOffset += fromPrefix;
            _totalRead += fromPrefix;
            return fromPrefix;
        }

        _idleCts.CancelAfter(45_000);
        try
        {
            int read = await _inner.ReadAsync(buffer[..maxCopy], _idleCts.Token).ConfigureAwait(false);
            _totalRead += read;
            return read;
        }
        finally
        {
            _idleCts.CancelAfter(Timeout.Infinite);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _idleCts.Dispose();
        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync()
    {
        _idleCts.Dispose();
        return base.DisposeAsync();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal static partial class MultipartStreamReader
{
    private const int ChunkSize = 1024 * 1024;
    private const int MaxPartHeaderBytes = 32 * 1024;

    public static bool TryExtractBoundary(string? contentType, out string boundary)
    {
        boundary = string.Empty;
        if (string.IsNullOrWhiteSpace(contentType) ||
            !contentType.Contains("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var match = BoundaryRegex().Match(contentType);
        if (!match.Success) return false;
        boundary = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return !string.IsNullOrWhiteSpace(boundary);
    }

    public static async Task<(string TempPartPath, string SafeFileName, string? Sender, long BytesWritten)> SaveFilePartAsync(
        PrefixedBoundedStream input,
        string boundary,
        Func<string?, (string TempPartPath, string SafeFileName)> targetFactory,
        Action<string, long> onProgress,
        CancellationToken ct)
    {
        byte[] firstDelimiter = Encoding.ASCII.GetBytes("--" + boundary);
        byte[] endDelimiter = Encoding.ASCII.GetBytes("\r\n--" + boundary);

        byte[] window = ArrayPool<byte>.Shared.Rent(ChunkSize + endDelimiter.Length);
        int windowLen = 0;
        string? senderOverride = null;

        try
        {
            while (true)
            {
                int delimIdx = IndexOf(window, windowLen, firstDelimiter);
                if (delimIdx >= 0)
                {
                    int afterDelim = delimIdx + firstDelimiter.Length;
                    if (afterDelim + 2 <= windowLen && window[afterDelim] == '-' && window[afterDelim + 1] == '-')
                        throw new InvalidDataException("No file part found in multipart upload");

                    int lineBreak = IndexOf(window, windowLen, "\r\n"u8, afterDelim);
                    if (lineBreak >= 0)
                    {
                        int headerStart = lineBreak + 2;
                        int headerEnd = IndexOf(window, windowLen, "\r\n\r\n"u8, headerStart);
                        if (headerEnd >= 0)
                        {
                            string partHeaders = Encoding.UTF8.GetString(window, headerStart, headerEnd - headerStart);
                            string? parsedName = ParseMultipartFilename(partHeaders);
                            int bodyStart = headerEnd + 4;

                            int rem = windowLen - bodyStart;
                            if (rem > 0)
                                Buffer.BlockCopy(window, bodyStart, window, 0, rem);
                            windowLen = rem;

                            if (parsedName != null)
                            {
                                var (tempPath, safeName) = targetFactory(parsedName);
                                try
                                {
                                    long written = await StreamUntilBoundaryAsync(
                                        input, tempPath, safeName, endDelimiter, window, windowLen, onProgress, ct).ConfigureAwait(false);
                                    return (tempPath, safeName, senderOverride, written);
                                }
                                catch
                                {
                                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                                    throw;
                                }
                            }

                            (windowLen, string? fieldVal) = await SkipFieldUntilBoundaryAsync(
                                input, endDelimiter, window, windowLen, ct).ConfigureAwait(false);
                            if (IsSenderField(partHeaders) && !string.IsNullOrWhiteSpace(fieldVal))
                                senderOverride = fieldVal.Trim();
                            continue;
                        }

                        if (headerStart > 0 && windowLen - headerStart > MaxPartHeaderBytes)
                            throw new InvalidDataException("Multipart part header too large");
                    }
                }
                else if (windowLen > MaxPartHeaderBytes)
                {
                    throw new InvalidDataException("Multipart opening boundary not found");
                }

                int space = Math.Min(16384, window.Length - windowLen);
                if (space <= 0)
                    throw new InvalidDataException("Multipart header buffer full");

                int n = await input.ReadAsync(window.AsMemory(windowLen, space), ct).ConfigureAwait(false);
                if (n <= 0)
                    throw new InvalidDataException("Unexpected end of multipart stream");
                windowLen += n;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(window);
        }
    }

    private static async Task<(int WindowLen, string? FieldValue)> SkipFieldUntilBoundaryAsync(
        PrefixedBoundedStream input,
        byte[] endDelimiter,
        byte[] window,
        int windowLen,
        CancellationToken ct)
    {
        using var fieldMs = new MemoryStream(256);
        int lookbackKeep = endDelimiter.Length;

        while (true)
        {
            int foundIdx = IndexOf(window, windowLen, endDelimiter);
            if (foundIdx >= 0)
            {
                if (foundIdx > 0 && fieldMs.Length + foundIdx <= 4096)
                    fieldMs.Write(window, 0, foundIdx);

                int afterCrLf = foundIdx + 2;
                int rem = windowLen - afterCrLf;
                Buffer.BlockCopy(window, afterCrLf, window, 0, rem);
                string? val = fieldMs.Length > 0 ? Encoding.UTF8.GetString(fieldMs.ToArray()) : null;
                return (rem, val);
            }

            if (windowLen > lookbackKeep)
            {
                int safe = windowLen - lookbackKeep;
                if (fieldMs.Length + safe <= 4096)
                    fieldMs.Write(window, 0, safe);
                Buffer.BlockCopy(window, safe, window, 0, lookbackKeep);
                windowLen = lookbackKeep;
            }

            int space = window.Length - windowLen;
            int read = await input.ReadAsync(window.AsMemory(windowLen, space), ct).ConfigureAwait(false);
            if (read <= 0)
                throw new InvalidDataException("Unexpected EOF while scanning multipart field");
            windowLen += read;
        }
    }

    private static async Task<long> StreamUntilBoundaryAsync(
        PrefixedBoundedStream input,
        string tempPath,
        string safeName,
        byte[] endDelimiter,
        byte[] window,
        int windowLen,
        Action<string, long> onProgress,
        CancellationToken ct)
    {
        await using var fs = new FileStream(
            tempPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            ChunkSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        long totalWritten = 0;
        long lastProgressTick = Environment.TickCount64;
        int lookbackKeep = endDelimiter.Length;

        while (true)
        {
            int foundIdx = IndexOf(window, windowLen, endDelimiter);
            if (foundIdx >= 0)
            {
                if (foundIdx > 0)
                {
                    await fs.WriteAsync(window.AsMemory(0, foundIdx), ct).ConfigureAwait(false);
                    totalWritten += foundIdx;
                }
                break;
            }

            if (windowLen > lookbackKeep)
            {
                int safeToFlush = windowLen - lookbackKeep;
                await fs.WriteAsync(window.AsMemory(0, safeToFlush), ct).ConfigureAwait(false);
                totalWritten += safeToFlush;
                Buffer.BlockCopy(window, safeToFlush, window, 0, lookbackKeep);
                windowLen = lookbackKeep;

                long now = Environment.TickCount64;
                if (now - lastProgressTick >= 200)
                {
                    lastProgressTick = now;
                    onProgress(safeName, totalWritten);
                }
            }

            int space = window.Length - windowLen;
            int read = await input.ReadAsync(window.AsMemory(windowLen, space), ct).ConfigureAwait(false);
            if (read <= 0)
            {
                if (windowLen > 0)
                {
                    await fs.WriteAsync(window.AsMemory(0, windowLen), ct).ConfigureAwait(false);
                    totalWritten += windowLen;
                }
                break;
            }
            windowLen += read;
        }

        await fs.FlushAsync(ct).ConfigureAwait(false);
        onProgress(safeName, totalWritten);
        return totalWritten;
    }

    private static bool IsSenderField(string headers) =>
        headers.Contains("name=\"sender\"", StringComparison.OrdinalIgnoreCase);

    private static string? ParseMultipartFilename(string headers)
    {
        var utf8Match = FilenameStarRegex().Match(headers);
        if (utf8Match.Success)
        {
            string val = Uri.UnescapeDataString(utf8Match.Groups[1].Value.Trim());
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }

        var plainMatch = FilenamePlainRegex().Match(headers);
        if (plainMatch.Success)
        {
            string val = plainMatch.Groups[1].Value.Trim();
            if (!string.IsNullOrWhiteSpace(val)) return val;
        }

        return null;
    }

    private static int IndexOf(byte[] haystack, int haystackLen, ReadOnlySpan<byte> needle, int startIndex = 0)
    {
        if (needle.Length == 0 || haystackLen - startIndex < needle.Length)
            return -1;
        int idx = haystack.AsSpan(startIndex, haystackLen - startIndex).IndexOf(needle);
        return idx >= 0 ? startIndex + idx : -1;
    }

    [GeneratedRegex(@"boundary=(?:""([^""]+)""|([^;\s]+))", RegexOptions.IgnoreCase)]
    private static partial Regex BoundaryRegex();

    [GeneratedRegex(@"filename\*=UTF-8''([^;\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex FilenameStarRegex();

    [GeneratedRegex(@"filename=""([^""\r\n]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex FilenamePlainRegex();
}
