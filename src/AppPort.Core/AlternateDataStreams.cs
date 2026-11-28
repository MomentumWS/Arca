using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

[assembly: InternalsVisibleTo("Arca.Transfer.Checks")]

namespace AppPort.Core;

/// <summary>Enumerates NTFS named data streams by metadata only.</summary>
public static class AlternateDataStreams
{
    private const int ErrorHandleEof = 38;
    private const int ErrorInvalidParameter = 87;
    private const uint FileNamedStreams = 0x00040000;
    private const int MaximumStreams = 100_000;

    public static IReadOnlyList<AlternateStreamInfo> Enumerate(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("命名数据流枚举仅支持 Windows。" );
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0')) throw new ArgumentException("必须提供文件的完整路径。", nameof(path));
        var fullPath = Path.GetFullPath(path);
        var nativePath = fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ? fullPath :
            fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath[2..] : @"\\?\" + fullPath;
        var streams = new List<AlternateStreamInfo>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var handle = FindFirstStreamW(nativePath, 0, out var data, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            ValidateInitialEnumerationFailure(error, () => SupportsNamedStreams(nativePath));
            return streams;
        }
        while (true)
        {
            if (!data.StreamName.Equals("::$DATA", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsValidName(data.StreamName) || data.StreamSize < 0)
                    throw new IOException("文件包含不能安全表示的命名数据流。" );
                if (!names.Add(data.StreamName)) throw new IOException("文件包含重复的命名数据流。" );
                if (streams.Count >= MaximumStreams) throw new IOException("命名数据流数量超过安全上限。" );
                streams.Add(new(data.StreamName, data.StreamSize));
            }
            if (FindNextStreamW(handle, out data)) continue;
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorHandleEof) break;
            throw NativeError(error);
        }
        return streams;
    }

    public static bool IsValidName(string name)
    {
        if (name is null || name.Length < 8 || !name.StartsWith(':') ||
            !name.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase)) return false;
        var stream = name[1..^6];
        return stream.Length is > 0 and <= 255 && stream is not ("." or "..") &&
            stream.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
            !stream.Contains(':') && !stream.Contains('/') && !stream.Contains('\\');
    }

    private static IOException NativeError(int error) => new($"无法枚举命名数据流（Win32 {error}）。", new Win32Exception(error));

    internal static void ValidateInitialEnumerationFailure(int error, Func<bool?> supportsNamedStreams)
    {
        if (error == ErrorHandleEof) return;
        // FindFirstStreamW reports 87 on filesystems without streams. Confirm the volume
        // capability so a real invalid-parameter failure on NTFS is not silently omitted.
        // https://learn.microsoft.com/windows/win32/api/fileapi/nf-fileapi-findfirststreamw
        if (error == ErrorInvalidParameter && supportsNamedStreams() == false) return;
        throw NativeError(error);
    }

    internal static bool? SupportsNamedStreams(string path)
    {
        var volumePath = new StringBuilder(32768);
        if (!GetVolumePathNameW(path, volumePath, (uint)volumePath.Capacity)) return null;
        if (!GetVolumeInformationW(volumePath.ToString(), null, 0, out _, out _, out var flags, null, 0)) return null;
        return (flags & FileNamedStreams) != 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindStreamData
    {
        public long StreamSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        public string StreamName;
    }

    private sealed class FindHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public FindHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => FindClose(handle);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern FindHandle FindFirstStreamW(string fileName, int infoLevel, out FindStreamData data, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(FindHandle handle, out FindStreamData data);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string fileName, StringBuilder volumePathName, uint bufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationW(string rootPathName, StringBuilder? volumeNameBuffer,
        uint volumeNameSize, out uint volumeSerialNumber, out uint maximumComponentLength,
        out uint fileSystemFlags, StringBuilder? fileSystemNameBuffer, uint fileSystemNameSize);
}
