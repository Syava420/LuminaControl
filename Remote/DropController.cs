using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace LuminaControl.Remote;

public sealed record DropItemDto(
    string Id,
    string Kind,
    string Direction,
    string Sender,
    string Title,
    string FileName,
    string MimeType,
    long SizeBytes,
    long CreatedUnixMs,
    bool IsUrl,
    bool Previewable,
    bool FileExists,
    string? TextContent,
    string? BatchId = null,
    DropLinkPreviewDto? LinkPreview = null
);

public sealed record DropStateDto(
    IReadOnlyList<DropItemDto> Items,
    string DropFolderPath
);

public sealed record DropProgressDto(
    string UploadId,
    string FileName,
    long BytesReceived,
    long TotalBytes,
    int Percent
);

internal sealed record DropStoredItem(
    string Id,
    string Kind,
    string Direction,
    string Sender,
    string Title,
    string FileName,
    string MimeType,
    long SizeBytes,
    long CreatedUnixMs,
    bool IsUrl,
    bool Previewable,
    string? TextContent,
    string? LocalPath,
    string? BatchId = null,
    DropLinkPreviewDto? LinkPreview = null
);

public sealed class DropController
{
    private const int MaxItems = 1000;
    private const int MaxTextLength = 256 * 1024;
    private static readonly Guid DownloadsFolderGuid = new("374DE290-123F-4565-9164-39C4925E467B");

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"
    };

    private static readonly HashSet<string> InvalidFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly Dictionary<string, string> MimeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp", [".gif"] = "image/gif", [".bmp"] = "image/bmp", [".svg"] = "image/svg+xml",
        [".mp4"] = "video/mp4", [".webm"] = "video/webm", [".mov"] = "video/quicktime", [".mkv"] = "video/x-matroska",
        [".m4v"] = "video/x-m4v", [".3gp"] = "video/3gpp", [".avi"] = "video/x-msvideo", [".ts"] = "video/mp2t",
        [".mp3"] = "audio/mpeg", [".wav"] = "audio/wav", [".ogg"] = "audio/ogg", [".flac"] = "audio/flac",
        [".m4a"] = "audio/mp4", [".aac"] = "audio/aac", [".opus"] = "audio/opus", [".amr"] = "audio/amr",
        [".wma"] = "audio/x-ms-wma", [".3ga"] = "audio/3gpp", [".mka"] = "audio/x-matroska", [".weba"] = "audio/webm",
        [".mid"] = "audio/midi", [".aiff"] = "audio/aiff", [".alac"] = "audio/alac",
        [".pdf"] = "application/pdf", [".txt"] = "text/plain; charset=utf-8", [".log"] = "text/plain; charset=utf-8",
        [".md"] = "text/markdown; charset=utf-8", [".json"] = "application/json; charset=utf-8",
        [".csv"] = "text/csv; charset=utf-8", [".zip"] = "application/zip", [".7z"] = "application/x-7z-compressed",
        [".rar"] = "application/vnd.rar", [".apk"] = "application/vnd.android.package-archive"
    };

    private readonly object _sync = new();
    private readonly List<DropStoredItem> _items = [];
    private readonly string _historyPath;

    public string DropFolderPath { get; }

    public event Action<DropStateDto>? DropChanged;
    public event Action<DropProgressDto>? ProgressChanged;

    public DropController()
    {
        DropFolderPath = ResolveDropFolder();
        _historyPath = Path.Combine(RemoteSettings.ConfigDir, "drop_history.json");
        Directory.CreateDirectory(DropFolderPath);
        CleanupStalePartFiles();
        LoadHistory();
    }

    public DropStateDto GetState()
    {
        lock (_sync) return BuildStateLocked();
    }

    public IReadOnlyList<(DropItemDto Item, string? LocalPath)> GetItemsWithPaths()
    {
        lock (_sync) return _items.Select(x => (ToDto(x), x.LocalPath)).ToList();
    }

    public (string TempPartPath, string SafeFileName) CreateUploadTarget(string? rawFileName)
    {
        Directory.CreateDirectory(DropFolderPath);
        return (Path.Combine(DropFolderPath, $".lumina_part_{Guid.NewGuid():N}.tmp"), SanitizeFileName(rawFileName));
    }

    public DropItemDto CompleteUploadedFile(string tempPartPath, string safeFileName, long sizeBytes, string? sender, string? batchId = null)
    {
        DropStateDto state;
        DropItemDto dto;
        lock (_sync)
        {
            Directory.CreateDirectory(DropFolderPath);
            string finalPath = AllocateUniquePathLocked(safeFileName);
            File.Move(tempPartPath, finalPath, overwrite: false);
            string finalName = Path.GetFileName(finalPath);
            bool isImage = ImageExtensions.Contains(Path.GetExtension(finalName));
            var stored = new DropStoredItem(
                CreateId(), isImage ? "image" : "file", "phone_to_pc",
                NormalizeSender(sender, "Телефон"), finalName, finalName, GetMimeType(finalName),
                sizeBytes, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                false, isImage, null, finalPath, NormalizeBatchId(batchId));
            (dto, state) = PrependItemLocked(stored);
        }
        DropChanged?.Invoke(state);
        return dto;
    }

    public DropItemDto? AddText(string? rawText, string direction, string? sender, string? batchId = null)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return null;
        string trimmed = rawText.Trim();
        if (trimmed.Length > MaxTextLength) trimmed = trimmed[..MaxTextLength];

        bool isUrl = Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri) &&
                     (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

        string firstLine = trimmed.Split('\n')[0].Trim();
        string title = firstLine.Length > 72 ? firstLine[..72] + "…" : firstLine;

        DropStateDto state;
        DropItemDto dto;
        lock (_sync)
        {
            var stored = new DropStoredItem(
                CreateId(), "text", direction,
                NormalizeSender(sender, direction == "pc_to_phone" ? "ПК" : "Телефон"),
                title, string.Empty, "text/plain; charset=utf-8",
                System.Text.Encoding.UTF8.GetByteCount(trimmed),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                isUrl, false, trimmed, null, NormalizeBatchId(batchId));
            (dto, state) = PrependItemLocked(stored);
        }

        DropChanged?.Invoke(state);
        if (isUrl && uri != null)
            _ = AttachLinkPreviewInBackgroundAsync(dto.Id, uri.AbsoluteUri);
        return dto;
    }

    public int AddPcFiles(IEnumerable<string> paths, string? batchId = null)
    {
        var added = new List<DropStoredItem>();
        DropStateDto? state = null;
        string? normalizedBatch = NormalizeBatchId(batchId) ?? (paths.Skip(1).Any() ? CreateId() : null);

        lock (_sync)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath)) continue;
                var info = new FileInfo(rawPath);
                bool isImage = ImageExtensions.Contains(info.Extension);
                added.Add(new DropStoredItem(
                    CreateId(), isImage ? "image" : "file", "pc_to_phone", "ПК",
                    info.Name, info.Name, GetMimeType(info.Name), info.Length, nowMs++,
                    false, isImage, null, info.FullName, normalizedBatch));
            }
            if (added.Count > 0)
            {
                for (int i = added.Count - 1; i >= 0; i--)
                    _items.Insert(0, added[i]);
                TrimAndPersistLocked();
                state = BuildStateLocked();
            }
        }

        if (state != null) DropChanged?.Invoke(state);
        return added.Count;
    }

    public async Task<int> AddPcPathsAsync(IEnumerable<string> rawPaths, string? batchId = null)
    {
        var list = rawPaths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        var directFiles = list.Where(File.Exists).ToList();
        var dirs = list.Where(Directory.Exists).ToList();
        string? sharedBatch = NormalizeBatchId(batchId) ?? (list.Count > 1 ? CreateId() : null);

        int count = directFiles.Count > 0 ? AddPcFiles(directFiles, sharedBatch) : 0;

        foreach (string dir in dirs)
        {
            string? zipPath = await BuildZipForFolderAsync(dir).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(zipPath) && File.Exists(zipPath))
            {
                count += AddPcFiles(new[] { zipPath }, sharedBatch);
            }
        }
        return count;
    }

    private async Task<string?> BuildZipForFolderAsync(string dirPath)
    {
        try
        {
            string folderName = SanitizeFileName(new DirectoryInfo(dirPath).Name);
            if (string.IsNullOrWhiteSpace(folderName)) folderName = "folder";
            string outDir = Path.Combine(DropFolderPath, "_folders");
            Directory.CreateDirectory(outDir);

            string zipPath = Path.Combine(outDir, $"{folderName}.zip");
            int suffix = 1;
            while (File.Exists(zipPath))
            {
                zipPath = Path.Combine(outDir, $"{folderName} ({suffix++}).zip");
            }

            string uploadId = CreateId();
            var files = new List<(string Full, string Rel, long Len)>();
            long total = 0;
            foreach (string full in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                try
                {
                    long len = new FileInfo(full).Length;
                    string rel = Path.GetRelativePath(dirPath, full).Replace('\\', '/');
                    files.Add((full, rel, len));
                    total += len;
                }
                catch { }
            }

            long copied = 0;
            long lastTick = 0;
            byte[] buf = new byte[256 * 1024];
            NotifyProgress(uploadId, $"{folderName}.zip", 0, Math.Max(total, 1));

            await using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 256 * 1024, useAsync: true))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (full, rel, _) in files)
                {
                    ZipArchiveEntry entry = archive.CreateEntry($"{folderName}/{rel}", CompressionLevel.NoCompression);
                    await using Stream entryStream = entry.Open();
                    await using var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 256 * 1024, useAsync: true);
                    int r;
                    while ((r = await src.ReadAsync(buf).ConfigureAwait(false)) > 0)
                    {
                        await entryStream.WriteAsync(buf.AsMemory(0, r)).ConfigureAwait(false);
                        copied += r;
                        long now = Environment.TickCount64;
                        if (now - lastTick >= 150)
                        {
                            lastTick = now;
                            NotifyProgress(uploadId, $"{folderName}.zip", copied, Math.Max(total, 1));
                        }
                    }
                }
            }

            NotifyProgress(uploadId, $"{folderName}.zip", Math.Max(total, 1), Math.Max(total, 1));
            return zipPath;
        }
        catch (Exception ex)
        {
            Logger.Log($"DropController: folder zip failed: {ex.Message}");
            return null;
        }
    }

    public DropItemDto AddPcImageBytes(
        byte[] pngBytes,
        string extension = ".png",
        string? batchId = null,
        string direction = "pc_to_phone",
        string sender = "ПК",
        string filePrefix = "clip")
    {
        Directory.CreateDirectory(DropFolderPath);
        string safePrefix = string.IsNullOrWhiteSpace(filePrefix) ? "clip" : filePrefix;
        string desired = $"{safePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}{extension}";
        DropStateDto state;
        DropItemDto dto;
        lock (_sync)
        {
            string finalPath = AllocateUniquePathLocked(desired);
            File.WriteAllBytes(finalPath, pngBytes);
            string finalName = Path.GetFileName(finalPath);
            var stored = new DropStoredItem(
                CreateId(), "image", direction, sender, finalName, finalName, GetMimeType(finalName),
                pngBytes.LongLength, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                false, true, null, finalPath, NormalizeBatchId(batchId));
            (dto, state) = PrependItemLocked(stored);
        }
        DropChanged?.Invoke(state);
        return dto;
    }

    public bool TryGetFileInfo(string id, out string fullPath, out string fileName, out string mimeType, out bool isImage)
    {
        lock (_sync)
        {
            var found = _items.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            if (found != null && !string.IsNullOrEmpty(found.LocalPath) && File.Exists(found.LocalPath))
            {
                fullPath = found.LocalPath;
                fileName = string.IsNullOrEmpty(found.FileName) ? Path.GetFileName(found.LocalPath) : found.FileName;
                mimeType = string.IsNullOrEmpty(found.MimeType) ? GetMimeType(fileName) : found.MimeType;
                isImage = found.Previewable;
                return true;
            }
        }
        fullPath = string.Empty;
        fileName = string.Empty;
        mimeType = "application/octet-stream";
        isImage = false;
        return false;
    }

    public bool DeleteItem(string id)
    {
        DropStateDto state;
        string? fileToDelete = null;
        lock (_sync)
        {
            int idx = _items.FindIndex(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            if (idx < 0) return false;
            var removed = _items[idx];
            _items.RemoveAt(idx);
            if (!string.IsNullOrEmpty(removed.LocalPath) &&
                (string.Equals(removed.Direction, "phone_to_pc", StringComparison.Ordinal) && IsInsideDropFolder(removed.LocalPath) ||
                 IsInsideFoldersCache(removed.LocalPath)))
            {
                fileToDelete = removed.LocalPath;
            }
            PersistLocked();
            state = BuildStateLocked();
        }
        if (!string.IsNullOrEmpty(fileToDelete))
        {
            try { if (File.Exists(fileToDelete)) File.Delete(fileToDelete); } catch { }
        }
        DropChanged?.Invoke(state);
        return true;
    }

    public void ClearItems()
    {
        DropStateDto state;
        List<string> folderZipsToDelete = [];
        lock (_sync)
        {
            foreach (var item in _items)
            {
                if (!string.IsNullOrEmpty(item.LocalPath) && IsInsideFoldersCache(item.LocalPath))
                    folderZipsToDelete.Add(item.LocalPath);
            }
            _items.Clear();
            PersistLocked();
            state = BuildStateLocked();
        }
        foreach (string path in folderZipsToDelete)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
        DropChanged?.Invoke(state);
    }

    public void NotifyProgress(string uploadId, string fileName, long bytesReceived, long totalBytes)
    {
        int pct = totalBytes > 0 ? Math.Clamp((int)Math.Round(bytesReceived * 100.0 / totalBytes), 0, 100) : 0;
        ProgressChanged?.Invoke(new DropProgressDto(uploadId, fileName, bytesReceived, totalBytes, pct));
    }

    public static bool TryCopyTextToPcClipboard(string text)
    {
        return ClipboardSyncController.TrySetTextWithRetry(text, suppressEcho: true);
    }

    public bool TryCopyItemToPcClipboard(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return false;
        string? localPath = null;
        string? text = null;
        bool isImage = false;
        lock (_sync)
        {
            var found = _items.FirstOrDefault(x => string.Equals(x.Id, itemId, StringComparison.Ordinal));
            if (found == null) return false;
            localPath = found.LocalPath;
            text = found.TextContent;
            isImage = found.Previewable || string.Equals(found.Kind, "image", StringComparison.Ordinal);
        }

        if (isImage && !string.IsNullOrEmpty(localPath) && File.Exists(localPath))
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(localPath);
                return ClipboardSyncController.TrySetImagePngWithRetry(bytes);
            }
            catch (Exception ex)
            {
                Logger.Log($"DropController: image clipboard error: {ex.Message}");
                return false;
            }
        }

        return !string.IsNullOrEmpty(text) && TryCopyTextToPcClipboard(text);
    }

    public static bool TryOpenUrlOnPc(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) { Logger.Log($"DropController: open URL error: {ex.Message}"); return false; }
    }

    public bool TryOpenItemOnPc(string id)
    {
        string? localPath = null;
        string? text = null;
        bool isUrl = false;
        lock (_sync)
        {
            var item = _items.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            if (item == null) return false;
            localPath = item.LocalPath;
            text = item.TextContent;
            isUrl = item.IsUrl;
        }
        if (!string.IsNullOrEmpty(localPath) && File.Exists(localPath))
        {
            try { Process.Start(new ProcessStartInfo(localPath) { UseShellExecute = true }); return true; }
            catch (Exception ex) { Logger.Log($"DropController: open file error: {ex.Message}"); return false; }
        }
        if (isUrl && !string.IsNullOrEmpty(text)) return TryOpenUrlOnPc(text);
        if (!string.IsNullOrEmpty(text)) return TryCopyTextToPcClipboard(text);
        return false;
    }

    public void OpenDropFolder()
    {
        try { Directory.CreateDirectory(DropFolderPath); Process.Start(new ProcessStartInfo(DropFolderPath) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Log($"DropController: open folder error: {ex.Message}"); }
    }

    public static string SanitizeFileName(string? rawName)
    {
        string name = Path.GetFileName((string.IsNullOrWhiteSpace(rawName) ? "file.bin" : rawName.Trim()).Replace('\\', '/'));
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] cleaned = new char[name.Length];
        int len = 0;
        foreach (char c in name) cleaned[len++] = (Array.IndexOf(invalid, c) >= 0 || c < 0x20) ? '_' : c;
        string result = new string(cleaned, 0, len).Trim(' ', '.');
        if (string.IsNullOrWhiteSpace(result)) return "file.bin";
        if (InvalidFileNames.Contains(Path.GetFileNameWithoutExtension(result))) result = "_" + result;
        if (result.Length > 180)
        {
            string ext = Path.GetExtension(result);
            if (ext.Length > 24) ext = ext[..24];
            result = result[..(180 - ext.Length)] + ext;
        }
        return result;
    }

    private async Task AttachLinkPreviewInBackgroundAsync(string itemId, string url)
    {
        DropLinkPreviewDto? preview = await LinkPreviewService.TryFetchAsync(url).ConfigureAwait(false);
        if (preview == null) return;

        DropStateDto? state = null;
        lock (_sync)
        {
            int idx = _items.FindIndex(x => string.Equals(x.Id, itemId, StringComparison.Ordinal));
            if (idx < 0) return;
            _items[idx] = _items[idx] with { LinkPreview = preview };
            PersistLocked();
            state = BuildStateLocked();
        }
        DropChanged?.Invoke(state);
    }

    private (DropItemDto Dto, DropStateDto State) PrependItemLocked(DropStoredItem stored)
    {
        _items.Insert(0, stored);
        TrimAndPersistLocked();
        return (ToDto(stored), BuildStateLocked());
    }

    private string AllocateUniquePathLocked(string safeName)
    {
        string candidate = Path.Combine(DropFolderPath, safeName);
        if (!File.Exists(candidate)) return candidate;
        string stem = Path.GetFileNameWithoutExtension(safeName);
        string ext = Path.GetExtension(safeName);
        for (int i = 1; i < 10000; i++)
        {
            string next = Path.Combine(DropFolderPath, $"{stem} ({i}){ext}");
            if (!File.Exists(next)) return next;
        }
        return Path.Combine(DropFolderPath, $"{stem}_{CreateId()[..6]}{ext}");
    }

    private bool IsInsideFoldersCache(string filePath)
    {
        try
        {
            string foldersRoot = Path.GetFullPath(Path.Combine(DropFolderPath, "_folders"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(filePath).StartsWith(foldersRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private void CleanupStalePartFiles()
    {
        try
        {
            foreach (string part in Directory.EnumerateFiles(DropFolderPath, ".lumina_part_*.tmp"))
            {
                try { File.Delete(part); } catch { }
            }
        }
        catch { }
    }

    private bool IsInsideDropFolder(string filePath)
    {
        try
        {
            string root = Path.GetFullPath(DropFolderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(filePath).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private DropStateDto BuildStateLocked() => new(_items.Select(ToDto).ToList(), DropFolderPath);

    private static DropItemDto ToDto(DropStoredItem s)
    {
        bool exists = s.Kind == "text" || (!string.IsNullOrEmpty(s.LocalPath) && File.Exists(s.LocalPath));
        return new DropItemDto(
            s.Id, s.Kind, s.Direction, s.Sender, s.Title, s.FileName, s.MimeType,
            s.SizeBytes, s.CreatedUnixMs, s.IsUrl, s.Previewable, exists, s.TextContent, s.BatchId, s.LinkPreview);
    }

    private void TrimAndPersistLocked()
    {
        if (_items.Count > MaxItems) _items.RemoveRange(MaxItems, _items.Count - MaxItems);
        PersistLocked();
    }

    private void LoadHistory()
    {
        try
        {
            if (!File.Exists(_historyPath)) return;
            var loaded = JsonSerializer.Deserialize<List<DropStoredItem>>(File.ReadAllText(_historyPath), HttpHelper.JsonOptions);
            if (loaded == null) return;
            lock (_sync)
            {
                _items.Clear();
                foreach (var item in loaded.Take(MaxItems)) _items.Add(item);
            }
        }
        catch (Exception ex) { Logger.Log($"DropController: load history error: {ex.Message}"); }
    }

    private void PersistLocked()
    {
        try
        {
            Directory.CreateDirectory(RemoteSettings.ConfigDir);
            string tempPath = _historyPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(_items, HttpHelper.JsonOptions));
            File.Move(tempPath, _historyPath, overwrite: true);
        }
        catch (Exception ex) { Logger.Log($"DropController: save history error: {ex.Message}"); }
    }

    private static string ResolveDropFolder()
    {
        string? downloads = null;
        try
        {
            if (SHGetKnownFolderPath(DownloadsFolderGuid, 0, IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
            {
                try { downloads = Marshal.PtrToStringUni(ptr); }
                finally { Marshal.FreeCoTaskMem(ptr); }
            }
        }
        catch { }
        return Path.Combine(string.IsNullOrWhiteSpace(downloads)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
            : downloads, "LuminaDrop");
    }

    private static string GetMimeType(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && MimeMap.TryGetValue(ext, out string? mime) ? mime : "application/octet-stream";
    }

    private static string NormalizeSender(string? sender, string fallback)
    {
        if (string.IsNullOrWhiteSpace(sender)) return fallback;
        string clean = sender.Trim();
        return clean.Length > 32 ? clean[..32] : clean;
    }

    private static string? NormalizeBatchId(string? batchId)
    {
        if (string.IsNullOrWhiteSpace(batchId)) return null;
        string clean = batchId.Trim();
        return clean.Length > 24 ? clean[..24] : clean;
    }

    private static string CreateId() => Guid.NewGuid().ToString("N")[..12];

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
