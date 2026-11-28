using System.IO.Compression;

namespace AppPort.Core;

/// <summary>Creates the portable single-file container; the inner manifest and object format remain version 1.</summary>
public static class BundleArchive
{
    public static async Task CreateAsync(string stagingDirectory, string archivePath, string? password = null,
        IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        stagingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(stagingDirectory));
        archivePath = Path.GetFullPath(archivePath);
        if (!PathPolicy.IsLocalAbsolute(archivePath) || File.Exists(archivePath) || Directory.Exists(archivePath))
            throw new IOException("请选择尚不存在的数据包文件，不覆盖原备份。");
        if (PathPolicy.IsWithin(archivePath, stagingDirectory)) throw new IOException("压缩文件不能位于备份暂存目录内部。");
        var parent = Path.GetDirectoryName(archivePath) ?? throw new IOException("数据包缺少存放目录。");
        var parentProbe = FileProbe.Inspect(parent, true);
        if (parentProbe.Status != Availability.Present) throw new IOException("数据包存放目录不可访问。" + parentProbe.Reason);

        using var staged = await BundleStore.OpenAsync(stagingDirectory, password, cancellationToken);
        if (staged.Manifest.State == BundleState.InProgress) throw new InvalidDataException("尚未提交的备份不能打包。");
        var files = EnumerateStagedFiles(stagingDirectory, cancellationToken);
        var temporary = Path.Combine(parent, $".{Path.GetFileName(archivePath)}.{Guid.NewGuid():N}.partial");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    long bytes = 0, completed = 0;
                    foreach (var file in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var name = Path.GetRelativePath(stagingDirectory, file).Replace('\\', '/');
                        // Ciphertext is incompressible; avoid spending CPU trying to deflate it again.
                        var compression = staged.Crypto.Encrypted && name != "bundle.json" ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
                        var entry = archive.CreateEntry(name, compression);
                        await using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                            FileOptions.Asynchronous | FileOptions.SequentialScan))
                        await using (var destination = entry.Open())
                        {
                            await input.CopyToAsync(destination, 131072, cancellationToken);
                            bytes += input.Length;
                        }
                        progress?.Report(new("压缩数据包", name, ++completed, bytes));
                    }
                }
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }
            // Validate the bytes read back from the completed container before publishing its final name.
            using (var candidate = await BundleStore.OpenAsync(temporary, password, cancellationToken))
                await BundleStore.VerifyAsync(candidate, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, archivePath, overwrite: false);
        }
        finally
        {
            // Only this invocation's exact GUID-owned file is removed. The staging data stays available on failure.
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static List<string> EnumerateStagedFiles(string directory, CancellationToken token)
    {
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var current = pending.Pop();
            var probe = FileProbe.Inspect(current, true);
            if (probe.Status != Availability.Present) throw new IOException("备份暂存目录不可读取。" + probe.Reason);
            foreach (var item in Directory.EnumerateFileSystemEntries(current))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("备份暂存目录含链接，未打包。");
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                var name = Path.GetRelativePath(directory, item).Replace('\\', '/') + (isDirectory ? "/" : "");
                if (!BundleArchiveReader.IsAllowedName(name)) throw new InvalidDataException("备份暂存目录含未识别对象：" + name);
                if (isDirectory) pending.Push(item);
                else
                {
                    var fileProbe = FileProbe.Inspect(item, false);
                    if (fileProbe.Status != Availability.Present) throw new IOException("备份暂存对象不可读取。" + fileProbe.Reason);
                    files.Add(item);
                }
            }
        }
        files.Sort(StringComparer.Ordinal);
        if (files.Count > BundleArchiveReader.MaximumEntries) throw new InvalidDataException("数据包对象数量超过此版本限制。");
        return files;
    }
}

internal sealed class BundleArchiveReader : IDisposable
{
    internal const int MaximumEntries = 2_000_001;
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _readLock = new(1, 1);

    public BundleArchiveReader(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.RandomAccess);
        try { _archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false); }
        catch { stream.Dispose(); throw; }
        try
        {
            if (_archive.Entries.Count > MaximumEntries) throw new InvalidDataException("数据包对象数量超过此版本限制。");
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in _archive.Entries)
            {
                var name = entry.FullName;
                if (!IsAllowedName(name) || !aliases.Add(name)) throw new InvalidDataException("数据包包含重复或无效的对象路径。");
                var unixKind = ((uint)entry.ExternalAttributes >> 16) & 0xF000;
                if (unixKind == 0xA000 || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("数据包包含不支持的链接对象。");
                var limit = name == "bundle.json" ? BundleStore.MaximumEnvelopeBytes : BlobStore.ChunkSize + 28L;
                if (entry.Length < 0 || entry.Length > limit || (name.EndsWith('/') && entry.Length != 0))
                    throw new InvalidDataException("数据包对象大小无效：" + name);
                _entries.Add(name, entry);
            }
            if (!_entries.ContainsKey("bundle.json")) throw new InvalidDataException("数据包缺少 Arca 备份清单。");
        }
        catch { _archive.Dispose(); throw; }
    }

    internal static bool IsAllowedName(string name)
    {
        if (name is "bundle.json" or "objects/") return true;
        if (!name.StartsWith("objects/", StringComparison.Ordinal)) return false;
        var pieces = name.Split('/');
        if (pieces.Length != 3 || pieces[1].Length != 2 || !pieces[1].All(IsLowerHex)) return false;
        if (pieces[2].Length == 0) return true;
        if (!pieces[2].EndsWith(".arcblob", StringComparison.Ordinal)) return false;
        var hash = pieces[2][..^8];
        return BundleStore.IsHash(hash) && hash.StartsWith(pieces[1], StringComparison.Ordinal);
    }

    private static bool IsLowerHex(char value) => value is >= '0' and <= '9' or >= 'a' and <= 'f';

    public async Task<byte[]> ReadAsync(string name, int? expectedLength, CancellationToken token)
    {
        if (!_entries.TryGetValue(name, out var entry)) throw new InvalidDataException("数据包缺少对象：" + name);
        if (expectedLength is not null && entry.Length != expectedLength.Value)
            throw new InvalidDataException("内容块长度不符：" + name);
        var length = checked((int)entry.Length);
        await _readLock.WaitAsync(token);
        try
        {
            await using var input = entry.Open();
            var bytes = new byte[length];
            await input.ReadExactlyAsync(bytes, token);
            var extra = new byte[1];
            if (await input.ReadAsync(extra, token) != 0) throw new InvalidDataException("数据包对象实际长度超出声明。");
            return bytes;
        }
        finally { _readLock.Release(); }
    }

    public void Dispose() { _archive.Dispose(); _readLock.Dispose(); }
}
