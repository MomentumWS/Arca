using System.Buffers;
using System.Security.Cryptography;

namespace AppPort.Core;

public static class BlobStore
{
    public const int ChunkSize = 4 * 1024 * 1024;

    public static async Task<StoredContent> CaptureAsync(Stream source, string bundleDirectory, BundleCrypto crypto,
        CancellationToken cancellationToken = default, bool flushToDisk = true)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        var usedLength = 0;
        var completed = false;
        try
        {
            var chunks = new List<BlobChunk>();
            using var fullHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long length = 0;
            while (true)
            {
                var count = 0;
                while (count < ChunkSize)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(count, ChunkSize - count), cancellationToken);
                    if (read == 0) break;
                    count += read;
                    usedLength = Math.Max(usedLength, count);
                }
                if (count == 0) break;
                fullHash.AppendData(buffer.AsSpan(0, count));
                var hash = Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, count))).ToLowerInvariant();
                var path = ObjectPath(bundleDirectory, hash);
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temporary = path + $".{Guid.NewGuid():N}.tmp";
                    try
                    {
                        var data = crypto.Protect(buffer.AsSpan(0, count), "Arca.Object.v1|" + hash);
                        await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                        {
                            await output.WriteAsync(data, cancellationToken);
                            await output.FlushAsync(cancellationToken);
                            if (flushToDisk) output.Flush(flushToDisk: true);
                        }
                        File.Move(temporary, path, false);
                    }
                    finally { if (File.Exists(temporary)) File.Delete(temporary); }
                }
                chunks.Add(new(hash, count));
                length += count;
            }
            completed = true;
            return new(length, Convert.ToHexString(fullHash.GetHashAndReset()).ToLowerInvariant(), chunks);
        }
        finally
        {
            if (crypto.Encrypted) CryptographicOperations.ZeroMemory(buffer.AsSpan(0, completed ? usedLength : ChunkSize));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static Task CopyToAsync(StoredContent content, Stream destination, string bundleDirectory, BundleCrypto crypto, CancellationToken cancellationToken = default)
        => CopyToAsync(content, destination, new OpenedBundle(bundleDirectory, new BackupManifest(), crypto), cancellationToken);

    public static async Task CopyToAsync(StoredContent content, Stream destination, OpenedBundle bundle, CancellationToken cancellationToken = default)
    {
        using var fullHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        foreach (var chunk in content.Chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stored = await bundle.ReadObjectAsync(chunk, cancellationToken);
            var plain = bundle.Crypto.Encrypted ? bundle.Crypto.Unprotect(stored, "Arca.Object.v1|" + chunk.Sha256) : stored;
            if (plain.Length != chunk.Length || Convert.ToHexString(SHA256.HashData(plain)).ToLowerInvariant() != chunk.Sha256)
                throw new InvalidDataException("内容块校验失败：" + chunk.Sha256);
            fullHash.AppendData(plain);
            await destination.WriteAsync(plain, cancellationToken);
            length += plain.Length;
        }
        if (length != content.Length || Convert.ToHexString(fullHash.GetHashAndReset()).ToLowerInvariant() != content.Sha256)
            throw new InvalidDataException("文件完整性校验失败。");
    }

    public static string ObjectPath(string directory, string hash)
    {
        if (!BundleStore.IsHash(hash)) throw new InvalidDataException("内容块标识无效。");
        return Path.Combine(directory, "objects", hash[..2], hash + ".arcblob");
    }
}
