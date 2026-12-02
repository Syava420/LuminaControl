using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LuminaControl.Remote;

public sealed partial class WendyPcBridge
{
    public void CancelTransfer(string id)
    {
        _batchCancelRequested = true;
        if (!string.IsNullOrWhiteSpace(id) && _activeTransfers.TryRemove(id, out var cts))
        {
            try { cts.Cancel(); } catch { }
        }
        else
        {
            foreach (var kv in _activeTransfers)
            {
                if (_activeTransfers.TryRemove(kv.Key, out var activeCts))
                {
                    try { activeCts.Cancel(); } catch { }
                }
            }
        }
        bool changed = false;
        lock (_sync)
        {
            int removed = string.IsNullOrWhiteSpace(id)
                ? _messages.RemoveAll(m => m.status is "uploading" or "downloading")
                : _messages.RemoveAll(m => m.id == id && m.status is "uploading" or "downloading");
            if (removed > 0)
            {
                PersistLocked();
                changed = true;
            }
        }
        if (changed) NotifyChanged();
    }

    public async Task UploadLocalFilesAsync(IEnumerable<string> paths)
    {
        if (string.IsNullOrEmpty(_targetIp)) return;
        _batchCancelRequested = false;

        foreach (string p in paths)
        {
            if (_batchCancelRequested || string.IsNullOrEmpty(_targetIp)) break;
            if (File.Exists(p))
            {
                string name = SanitizeFileName(Path.GetFileName(p));
                long size = new FileInfo(p).Length;
                await using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 512 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await UploadStreamInternalAsync(fs, name, size, p).ConfigureAwait(false);
            }
            else if (Directory.Exists(p))
            {
                await UploadDirectoryAsZipAsync(p).ConfigureAwait(false);
            }
            if (_batchCancelRequested) break;
        }
    }

    private async Task UploadDirectoryAsZipAsync(string dirPath)
    {
        if (string.IsNullOrEmpty(_targetIp) || !Directory.Exists(dirPath)) return;
        string folderName = SanitizeFileName(new DirectoryInfo(dirPath).Name);
        if (string.IsNullOrWhiteSpace(folderName)) folderName = "folder";
        string zipName = $"{folderName}.zip";
        string id = Guid.NewGuid().ToString();

        var fileList = new List<(string FullPath, string RelPath, long Size)>();
        long totalBytes = 0;
        try
        {
            foreach (string full in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    long len = new FileInfo(full).Length;
                    string rel = Path.GetRelativePath(dirPath, full).Replace('\\', '/');
                    fileList.Add((full, rel, len));
                    totalBytes += len;
                }
                catch { }
            }
        }
        catch { }

        var msg = new WendyMsg
        {
            id = id,
            sender = _nickname,
            type = "file",
            filename = zipName,
            size = Math.Max(0, totalBytes),
            loadedBytes = 0,
            mimeType = "application/zip",
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            isMine = true,
            status = "uploading",
            stageText = "Подготовка папки",
            progress = 0,
            downloaded = false,
            localPath = "",
            roomKey = _roomKey
        };
        UpsertAndSave(msg);
        NotifyChanged();

        var cts = new CancellationTokenSource();
        _activeTransfers[id] = cts;
        string tempDir = Path.Combine(Path.GetTempPath(), "lumina_wendy_zip");
        Directory.CreateDirectory(tempDir);
        string tempZipPath = Path.Combine(tempDir, $"{id}.zip");

        try
        {
            long copiedTotal = 0;
            long lastTick = 0;
            byte[] buf = new byte[256 * 1024];

            await using (var zipFs = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
            using (var archive = new ZipArchive(zipFs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (full, rel, _) in fileList)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    string entryPath = $"{folderName}/{rel}";
                    ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.NoCompression);
                    await using Stream entryStream = entry.Open();
                    await using var srcFs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024, useAsync: true);
                    int read;
                    while ((read = await srcFs.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        await entryStream.WriteAsync(buf.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                        copiedTotal += read;
                        long tick = Environment.TickCount64;
                        if (tick - lastTick >= 150)
                        {
                            lastTick = tick;
                            msg.loadedBytes = copiedTotal;
                            msg.progress = totalBytes > 0 ? (int)Math.Clamp(copiedTotal * 100L / totalBytes, 1, 99) : 50;
                            NotifyChanged();
                        }
                    }
                }
            }

            cts.Token.ThrowIfCancellationRequested();
            long zipSize = new FileInfo(tempZipPath).Length;
            msg.stageText = "";
            msg.size = zipSize;
            msg.loadedBytes = 0;
            msg.progress = 0;
            NotifyChanged();

            await using var uploadStream = new FileStream(tempZipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024, useAsync: true);
            await UploadStreamInternalAsync(uploadStream, zipName, zipSize, "", id, cts).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (_messages.RemoveAll(m => m.id == id) > 0) PersistLocked();
            }
            NotifyChanged();
        }
        catch (Exception ex)
        {
            msg.stageText = "";
            msg.status = "error";
            _error = $"Не удалось упаковать {folderName}: {ex.Message}";
            UpsertAndSave(msg);
            NotifyChanged();
        }
        finally
        {
            _activeTransfers.TryRemove(id, out _);
            cts.Dispose();
            try { if (File.Exists(tempZipPath)) File.Delete(tempZipPath); } catch { }
        }
    }

    public async Task<(bool Ok, string? Error)> UploadStreamInternalAsync(
        Stream source,
        string rawFileName,
        long sizeBytes,
        string localSourcePath = "",
        string? existingMsgId = null,
        CancellationTokenSource? existingCts = null)
    {
        if (string.IsNullOrEmpty(_targetIp)) return (false, "not_connected");
        string safeName = SanitizeFileName(rawFileName);
        string id = string.IsNullOrEmpty(existingMsgId) ? Guid.NewGuid().ToString() : existingMsgId;

        if (_isHostingRoom)
        {
            string storedPath = !string.IsNullOrEmpty(localSourcePath) && File.Exists(localSourcePath)
                ? localSourcePath
                : AllocateUniquePath(_downloadsDir, safeName);
            if (storedPath != localSourcePath)
            {
                await using var outFs = new FileStream(storedPath, FileMode.Create, FileAccess.Write, FileShare.None, 512 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await source.CopyToAsync(outFs, 512 * 1024).ConfigureAwait(false);
            }
            long actualSize = new FileInfo(storedPath).Length;
            string hostName = Path.GetFileName(storedPath);
            string hostUrl = $"/files/{Uri.EscapeDataString(hostName)}";
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            string msgRoomKey = _roomKey;
            var hostMsg = new WendyMsg
            {
                id = id, sender = _nickname, type = "file", filename = hostName, size = actualSize,
                url = hostUrl, mimeType = GuessMime(hostName), timestamp = ts, isMine = true,
                status = "done", progress = 100, downloaded = true, localPath = storedPath,
                roomKey = msgRoomKey
            };
            UpsertAndSave(hostMsg);
            await _hostServer.BroadcastJsonAsync(new { type = "file", id, sender = _nickname, filename = hostName, size = actualSize, url = hostUrl, timestamp = ts }, msgRoomKey).ConfigureAwait(false);
            NotifyChanged();
            return (true, null);
        }

        string baseUrl = $"http://{_targetIp}:{_targetPort}";

        WendyMsg msg;
        lock (_sync)
        {
            msg = _messages.FirstOrDefault(m => m.id == id) ?? new WendyMsg();
        }
        msg.id = id;
        msg.sender = _nickname;
        msg.type = "file";
        msg.filename = safeName;
        msg.size = Math.Max(0, sizeBytes);
        msg.loadedBytes = 0;
        msg.mimeType = GuessMime(safeName);
        if (msg.timestamp == 0) msg.timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        msg.isMine = true;
        msg.status = "uploading";
        msg.stageText = "";
        msg.progress = 0;
        msg.downloaded = !string.IsNullOrEmpty(localSourcePath) && File.Exists(localSourcePath);
        msg.localPath = localSourcePath;
        if (string.IsNullOrEmpty(msg.roomKey)) msg.roomKey = _roomKey;
        UpsertAndSave(msg);
        NotifyChanged();

        var cts = existingCts ?? new CancellationTokenSource();
        _activeTransfers[id] = cts;

        try
        {
            const int maxAttempts = 3;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (attempt > 1)
                    {
                        msg.stageText = $"Повтор {attempt - 1}/2";
                        msg.progress = 0;
                        msg.loadedBytes = 0;
                        NotifyChanged();
                        await Task.Delay(1200 * (attempt - 1), cts.Token).ConfigureAwait(false);
                        if (source.CanSeek) source.Position = 0;
                        msg.stageText = "";
                    }

                    var progressStream = new ProgressReadStream(source, sizeBytes, (pct, loaded) =>
                    {
                        if (msg.progress != pct || Math.Abs(loaded - msg.loadedBytes) >= 128 * 1024)
                        {
                            msg.progress = pct;
                            msg.loadedBytes = loaded;
                            NotifyChanged();
                        }
                    });
                    var streamContent = new StreamContent(progressStream, 512 * 1024);
                    streamContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    if (sizeBytes >= 0) streamContent.Headers.ContentLength = sizeBytes;

                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/upload?filename={Uri.EscapeDataString(safeName)}");
                    req.Headers.Add("X-Filename", Uri.EscapeDataString(safeName));
                    req.Headers.Add("X-Sender", Uri.EscapeDataString(_nickname));
                    req.Headers.Add("X-Message-Id", id);
                    req.Content = streamContent;

                    using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                    string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}");

                    string finalUrl = $"{baseUrl}/files/{Uri.EscapeDataString(safeName)}";
                    long finalSize = Math.Max(0, sizeBytes);
                    try
                    {
                        using var doc = JsonDocument.Parse(body);
                        if (doc.RootElement.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()))
                            finalUrl = u.GetString()!;
                        if (doc.RootElement.TryGetProperty("filename", out var fn) && fn.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fn.GetString()))
                            safeName = fn.GetString()!;
                        if (doc.RootElement.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long sv) && sv > 0)
                            finalSize = sv;
                    }
                    catch { }

                    msg.stageText = "";
                    msg.filename = safeName;
                    msg.size = finalSize;
                    msg.loadedBytes = finalSize;
                    msg.url = finalUrl;
                    msg.status = "done";
                    msg.progress = 100;
                    UpsertAndSave(msg);
                    NotifyChanged();
                    return (true, null);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch when (!cts.Token.IsCancellationRequested && !_batchCancelRequested && source.CanSeek && attempt < maxAttempts)
                {
                    // Transient LAN/Wi-Fi blip: seek back to start and retry cleanly.
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                if (_messages.RemoveAll(m => m.id == id) > 0) PersistLocked();
            }
            NotifyChanged();
            return (false, "canceled");
        }
        catch (Exception ex)
        {
            msg.stageText = "";
            msg.status = "error";
            _error = $"Не удалось отправить {safeName}: {ex.Message}";
            UpsertAndSave(msg);
            NotifyChanged();
            return (false, ex.Message);
        }
        finally
        {
            if (existingCts == null)
            {
                _activeTransfers.TryRemove(id, out _);
                cts.Dispose();
            }
        }
    }

    public async Task DownloadOrOpenAsync(string msgId, string fileUrl, string filename, bool forceDownload)
    {
        WendyMsg? existing;
        lock (_sync)
        {
            existing = _messages.FirstOrDefault(m => m.id == msgId);
            if (!forceDownload && existing != null && !string.IsNullOrEmpty(existing.localPath) && File.Exists(existing.localPath))
            {
                OpenWithShell(existing.localPath);
                return;
            }
        }

        string safeName = SanitizeFileName(string.IsNullOrWhiteSpace(filename) ? "file" : filename);
        if (string.IsNullOrWhiteSpace(fileUrl)) return;
        if (fileUrl.StartsWith("/", StringComparison.Ordinal))
        {
            if (_isHostingRoom && existing != null && !string.IsNullOrEmpty(existing.localPath) && File.Exists(existing.localPath))
            {
                OpenWithShell(existing.localPath);
                return;
            }
            if (!string.IsNullOrEmpty(_targetIp) && _targetPort > 0)
            {
                fileUrl = $"http://{_targetIp}:{_targetPort}{fileUrl}";
            }
        }

        if (existing != null)
        {
            existing.status = "downloading";
            existing.progress = 0;
            NotifyChanged();
        }

        string dst = UniqueFilePath(_downloadsDir, safeName);
        string partPath = dst + ".part";
        try
        {
            using var resp = await _http.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? (existing?.size ?? 0);

            const int chunkSize = 512 * 1024;
            await using var remoteStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, chunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buf = new byte[chunkSize];
                long done = 0;
                long lastEmit = 0;
                int read;
                while ((read = await remoteStream.ReadAsync(buf).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read)).ConfigureAwait(false);
                    done += read;
                    long tick = Environment.TickCount64;
                    if (existing != null && total > 0 && tick - lastEmit >= 120)
                    {
                        lastEmit = tick;
                        existing.loadedBytes = done;
                        existing.progress = (int)Math.Clamp(done * 100L / total, 1, 99);
                        NotifyChanged();
                    }
                }
            }
            dst = UniqueFilePath(_downloadsDir, safeName);
            File.Move(partPath, dst, overwrite: true);

            if (existing != null)
            {
                existing.status = "done";
                existing.progress = 100;
                existing.downloaded = true;
                existing.localPath = dst;
                UpsertAndSave(existing);
            }
            NotifyChanged();
            OpenWithShell(dst);
        }
        catch (Exception ex)
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            if (existing != null)
            {
                existing.status = "error";
                UpsertAndSave(existing);
            }
            _error = $"Не удалось скачать {safeName}: {ex.Message}";
            NotifyChanged();
        }
    }

    public async Task<(bool Ok, byte[] Bytes, string ContentType)> ProxyRemoteFileAsync(string url)
    {
        if (url.StartsWith("/files/", StringComparison.Ordinal))
        {
            string name = SanitizeFileName(Uri.UnescapeDataString(url["/files/".Length..]).Trim('/'));
            string? local = ResolveLocalFilePath(name);
            if (string.IsNullOrEmpty(local))
            {
                string cand = Path.Combine(_downloadsDir, name);
                if (File.Exists(cand)) local = cand;
            }
            if (!string.IsNullOrEmpty(local) && File.Exists(local) && new FileInfo(local).Length <= 25 * 1024 * 1024)
            {
                return (true, await File.ReadAllBytesAsync(local).ConfigureAwait(false), GuessMime(name));
            }
            return (false, [], "");
        }
        if (string.IsNullOrEmpty(_targetIp) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (false, [], "");
        if (!string.Equals(uri.Host, _targetIp, StringComparison.OrdinalIgnoreCase)) return (false, [], "");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var resp = await _http.GetAsync(uri, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, [], "");
            if (resp.Content.Headers.ContentLength > 25 * 1024 * 1024) return (false, [], "");
            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            string ext = Path.GetExtension(uri.AbsolutePath);
            return (true, bytes, GuessMime($"x{ext}"));
        }
        catch
        {
            return (false, [], "");
        }
    }

    private sealed class ProgressReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _total;
        private readonly Action<int, long> _onProgress;
        private long _read;
        private long _lastTick;

        public ProgressReadStream(Stream inner, long total, Action<int, long> onProgress)
        {
            _inner = inner;
            _total = total;
            _onProgress = onProgress;
        }

        public override bool CanRead => true;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => _total;
        public override long Position { get => _inner.CanSeek ? _inner.Position : _read; set { if (_inner.CanSeek) _inner.Position = value; else throw new NotSupportedException(); } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = _inner.Read(buffer, offset, count);
            Report(n);
            return n;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int n = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Report(n);
            return n;
        }
        private void Report(int n)
        {
            if (n <= 0 || _total <= 0) return;
            _read += n;
            long tick = Environment.TickCount64;
            if (tick - _lastTick >= 150)
            {
                _lastTick = tick;
                _onProgress((int)Math.Clamp(_read * 100L / _total, 1, 99), _read);
            }
        }
        public override long Seek(long offset, SeekOrigin origin) => _inner.CanSeek ? _inner.Seek(offset, origin) : throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
