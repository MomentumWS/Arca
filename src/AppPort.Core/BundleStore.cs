using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppPort.Core;

public sealed class BundleCrypto : IDisposable
{
    private byte[]? _key;
    public bool Encrypted => _key is not null;
    public string Salt { get; }
    public int Iterations { get; }
    private BundleCrypto(byte[]? key, string salt, int iterations) { _key = key; Salt = salt; Iterations = iterations; }

    public static BundleCrypto Create(string? password)
    {
        if (string.IsNullOrEmpty(password)) return new(null, "", 0);
        var salt = RandomNumberGenerator.GetBytes(16);
        return new(Rfc2898DeriveBytes.Pbkdf2(password, salt, 300000, HashAlgorithmName.SHA256, 32), Convert.ToBase64String(salt), 300000);
    }

    internal static BundleCrypto Open(bool encrypted, string salt, int iterations, string? password)
    {
        if (!encrypted) return new(null, "", 0);
        if (string.IsNullOrEmpty(password)) throw new CryptographicException("此备份已加密，请输入备份密码。");
        var saltBytes = Convert.FromBase64String(salt);
        if (saltBytes.Length != 16 || iterations is < 100000 or > 2000000) throw new InvalidDataException("备份加密参数无效。");
        return new(Rfc2898DeriveBytes.Pbkdf2(password, saltBytes, iterations, HashAlgorithmName.SHA256, 32), salt, iterations);
    }

    internal byte[] Protect(ReadOnlySpan<byte> data, string identity)
    {
        if (_key is null) return data.ToArray();
        var result = new byte[28 + data.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(result.AsSpan(0, 12), data, result.AsSpan(28), result.AsSpan(12, 16), Encoding.UTF8.GetBytes(identity));
        return result;
    }

    internal byte[] Unprotect(ReadOnlySpan<byte> data, string identity)
    {
        if (_key is null) return data.ToArray();
        if (data.Length < 28) throw new InvalidDataException("加密对象长度无效。");
        var result = new byte[data.Length - 28];
        using var aes = new AesGcm(_key, 16);
        aes.Decrypt(data[..12], data[28..], data.Slice(12, 16), result, Encoding.UTF8.GetBytes(identity));
        return result;
    }

    public void Dispose() { if (_key is not null) CryptographicOperations.ZeroMemory(_key); _key = null; }
}

public sealed class OpenedBundle : IDisposable
{
    private readonly BundleArchiveReader? _archive;
    public string Directory { get; }
    public BackupManifest Manifest { get; }
    public BundleCrypto Crypto { get; }
    public bool IsArchive => _archive is not null;

    public OpenedBundle(string directory, BackupManifest manifest, BundleCrypto crypto)
    { Directory = directory; Manifest = manifest; Crypto = crypto; }

    internal OpenedBundle(string path, BackupManifest manifest, BundleCrypto crypto, BundleArchiveReader archive)
        : this(path, manifest, crypto) => _archive = archive;

    internal async Task<byte[]> ReadObjectAsync(BlobChunk chunk, CancellationToken token)
    {
        if (!BundleStore.IsHash(chunk.Sha256) || chunk.Length is < 1 or > BlobStore.ChunkSize)
            throw new InvalidDataException("内容块索引无效。");
        var expected = chunk.Length + (Crypto.Encrypted ? 28 : 0);
        if (_archive is not null)
            return await _archive.ReadAsync($"objects/{chunk.Sha256[..2]}/{chunk.Sha256}.arcblob", expected, token);
        var path = BlobStore.ObjectPath(Directory, chunk.Sha256);
        var probe = FileProbe.Inspect(path, false);
        if (probe.Status != Availability.Present) throw new IOException("备份内容块不可访问：" + chunk.Sha256);
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != expected) throw new InvalidDataException("内容块长度不符：" + chunk.Sha256);
        var data = new byte[expected];
        await input.ReadExactlyAsync(data, token);
        return data;
    }

    public void Dispose() { _archive?.Dispose(); Crypto.Dispose(); }
}

public static class BundleStore
{
    internal const long MaximumEnvelopeBytes = 192L * 1024 * 1024;
    private sealed record Envelope(string Format, int Version, bool Encrypted, string Salt, int Iterations, string Data);

    public static async Task SaveAsync(string directory, BackupManifest manifest, BundleCrypto crypto, CancellationToken cancellationToken = default)
    {
        var serialized = JsonSerializer.SerializeToUtf8Bytes(manifest, RuleCatalog.JsonOptions);
        var protectedData = crypto.Protect(serialized, "Arca.Manifest.v1");
        if (protectedData.Length > MaximumEnvelopeBytes * 3 / 4 - 4096)
            throw new InvalidDataException("备份清单超过此版本可读取的大小限制，未提交完成状态。");
        var envelope = new Envelope("Arca.Bundle", 1, crypto.Encrypted, crypto.Salt, crypto.Iterations, Convert.ToBase64String(protectedData));
        var path = Path.Combine(directory, "bundle.json");
        var temporary = Path.Combine(directory, $".manifest-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await JsonSerializer.SerializeAsync(stream, envelope, RuleCatalog.JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static async Task<OpenedBundle> OpenAsync(string directory, string? password = null, CancellationToken cancellationToken = default)
    {
        directory = Path.GetFullPath(directory);
        BundleArchiveReader? archive = null;
        byte[] envelopeData;
        try
        {
            if (File.Exists(directory))
            {
                var probe = FileProbe.Inspect(directory, false);
                if (probe.Status != Availability.Present) throw new IOException("备份文件不可读取。" + probe.Reason);
                archive = new BundleArchiveReader(directory);
                envelopeData = await archive.ReadAsync("bundle.json", null, cancellationToken);
            }
            else
            {
                var probe = FileProbe.Inspect(directory, true);
                if (probe.Status != Availability.Present) throw new IOException("备份目录不可读取。" + probe.Reason);
                var path = Path.Combine(directory, "bundle.json");
                var envelopeProbe = FileProbe.Inspect(path, false);
                if (envelopeProbe.Status != Availability.Present) throw new IOException("找不到可读取的 Arca 备份清单。");
                await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (input.Length > MaximumEnvelopeBytes) throw new InvalidDataException("备份清单过大，未加载。");
                envelopeData = new byte[checked((int)input.Length)];
                await input.ReadExactlyAsync(envelopeData, cancellationToken);
            }
        }
        catch { archive?.Dispose(); throw; }
        BundleCrypto? crypto = null;
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(envelopeData, RuleCatalog.JsonOptions)
                ?? throw new InvalidDataException("备份清单为空。");
            if (envelope.Format != "Arca.Bundle" || envelope.Version != 1 || envelope.Data is null || envelope.Salt is null)
                throw new InvalidDataException("不支持此备份格式。");
            crypto = BundleCrypto.Open(envelope.Encrypted, envelope.Salt, envelope.Iterations, password);
            var plain = crypto.Unprotect(Convert.FromBase64String(envelope.Data), "Arca.Manifest.v1");
            var manifest = JsonSerializer.Deserialize<BackupManifest>(plain, RuleCatalog.JsonOptions) ?? throw new InvalidDataException("备份清单为空。");
            ValidateManifest(manifest);
            return archive is null ? new(directory, manifest, crypto) : new(directory, manifest, crypto, archive);
        }
        catch { crypto?.Dispose(); archive?.Dispose(); throw; }
    }

    public static async Task VerifyAsync(OpenedBundle bundle, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ValidateManifest(bundle.Manifest);
        if (bundle.Manifest.State == BundleState.InProgress) throw new InvalidDataException("备份尚未完成提交，不能恢复。");
        long files = 0, bytes = 0;
        foreach (var content in bundle.Manifest.Files.Where(file => !file.IsDirectory).SelectMany(file =>
            new[] { file.Content! }.Concat(file.AlternateStreams.Select(stream => stream.Content)))
            .Concat(bundle.Manifest.Roots.Where(root => root.RegistryContent is not null).Select(root => root.RegistryContent!)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await BlobStore.CopyToAsync(content, Stream.Null, bundle, cancellationToken);
            progress?.Report(new("校验数据", $"{++files} 项", files, bytes += content.Length));
        }
    }

    public static void ValidateManifest(BackupManifest manifest)
    {
        if (manifest.Format != "Arca.Bundle" || manifest.Version != 1 || !Enum.IsDefined(manifest.State) ||
            manifest.Roots is null || manifest.Files is null || manifest.Applications is null || manifest.Issues is null ||
            manifest.Roots.Count > 50000 || manifest.Files.Count > 500000)
            throw new InvalidDataException("备份清单结构或数量无效。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var applicationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var application in manifest.Applications)
            if (application is null || application.Application is null || !SafeId(application.Application.Id) ||
                !applicationIds.Add(application.Application.Id)) throw new InvalidDataException("软件标识缺失或重复。");
        foreach (var application in manifest.Applications)
        {
            if (application.EntryPoints is null || application.EntryPoints.Count > 64) throw new InvalidDataException("软件入口数量无效。");
            foreach (var entry in application.EntryPoints)
                if (entry is null || string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 256 ||
                    entry.RelativeExecutable is null || !SafeRelative(entry.RelativeExecutable) || !entry.RelativeExecutable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    entry.Arguments is null || entry.Arguments.Length > 32767 || entry.Arguments.Contains('\0') ||
                    entry.RelativeWorkingDirectory is null || (entry.RelativeWorkingDirectory is not ("" or ".") && !SafeRelative(entry.RelativeWorkingDirectory)))
                    throw new InvalidDataException("软件入口结构或相对路径无效。");
        }
        if (manifest.CaptureComplete && (manifest.Roots.Count == 0 || applicationIds.Count == 0 ||
            manifest.Issues.Any(issue => issue is null || issue.Level == TransferIssueLevel.Error)))
            throw new InvalidDataException("完成状态与备份范围或问题清单不一致。");
        var rootFiles = new Dictionary<string, List<BackupFile>>(StringComparer.Ordinal);
        foreach (var root in manifest.Roots)
        {
            if (root is null || root.Source is null || !SafeId(root.Id) || !ids.Add(root.Id) || !Enum.IsDefined(root.Source.Kind) ||
                !applicationIds.Contains(root.ApplicationId) || root.Source.Path is null || root.Source.PortablePath is null)
                throw new InvalidDataException("备份位置标识无效或重复。");
            rootFiles[root.Id] = [];
            if (root.RegistryContent is not null) ValidateContent(root.RegistryContent);
        }
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (file is null || !ids.Contains(file.RootId) || !SafeRelative(file.RelativePath) || file.AlternateStreams is null ||
                !paths.Add(file.RootId + "|" + file.RelativePath)) throw new InvalidDataException("备份文件路径无效或重复。");
            rootFiles[file.RootId].Add(file);
            if (file.IsDirectory)
            {
                if (file.Content is not null || file.AlternateStreams.Count > 0) throw new InvalidDataException("目录对象结构无效。");
            }
            else
            {
                if (file.Content is null) throw new InvalidDataException("文件缺少内容记录。");
                ValidateContent(file.Content);
                var streams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var stream in file.AlternateStreams)
                {
                    if (stream is null || !AlternateDataStreams.IsValidName(stream.Name) || !streams.Add(stream.Name))
                        throw new InvalidDataException("备用数据流名称无效或重复。");
                    ValidateContent(stream.Content);
                }
            }
        }
        foreach (var root in manifest.Roots)
        {
            var files = rootFiles[root.Id];
            if (root.Source.Kind == AssociationKind.Registry)
            {
                if (files.Count > 0 || (manifest.CaptureComplete && root.RegistryContent is null))
                    throw new InvalidDataException("注册表位置缺少内容或混入文件对象。");
            }
            else
            {
                if (root.RegistryContent is not null) throw new InvalidDataException("文件位置混入注册表对象。");
                if (root.Source.Kind == AssociationKind.File && (files.Count > 1 || files.Any(file => file.IsDirectory || file.RelativePath.Length != 0)))
                    throw new InvalidDataException("单文件位置结构无效。");
                if (manifest.CaptureComplete && !files.Any(file => file.RelativePath.Length == 0 &&
                    file.IsDirectory == (root.Source.Kind == AssociationKind.Directory)))
                    throw new InvalidDataException("已完成备份缺少源根对象。");
            }
        }
    }

    public static bool SafeRelative(string? path) => path is not null && !Path.IsPathRooted(path) && !path.Contains(':') &&
        (path.Length == 0 || path.Split(['\\', '/']).All(segment => segment.Length > 0 && segment is not ("." or "..") &&
            segment.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !segment.Any(char.IsControl) && !segment.EndsWith('.') && !segment.EndsWith(' ') &&
            !new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(segment.Split('.')[0], StringComparer.OrdinalIgnoreCase)));
    public static bool SafeId(string? id) => id is not null && Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,80}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    internal static bool IsHash(string? hash) => hash is not null && Regex.IsMatch(hash, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static void ValidateContent(StoredContent content)
    {
        if (content is null || content.Length < 0 || !IsHash(content.Sha256) || content.Chunks is null || content.Chunks.Count > 2000000)
            throw new InvalidDataException("内容索引无效。");
        long length = 0;
        foreach (var chunk in content.Chunks)
        {
            if (chunk is null || !IsHash(chunk.Sha256) || chunk.Length is < 1 or > BlobStore.ChunkSize)
                throw new InvalidDataException("内容块索引无效。");
            length = checked(length + chunk.Length);
        }
        if (length != content.Length) throw new InvalidDataException("内容块长度与文件长度不符。");
    }
}
