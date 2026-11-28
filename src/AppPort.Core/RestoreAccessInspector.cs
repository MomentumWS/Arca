using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;

namespace AppPort.Core;

/// <summary>Checks directory access without creating files, changing ACLs, or claiming a future write is guaranteed.</summary>
public static class RestoreAccessInspector
{
    private const uint AddFile = 0x2, AddDirectory = 0x4;

    public static List<TransferIssue> Inspect(BackupManifest manifest, IReadOnlyList<RestoreMapping> mappings,
        string journalDirectory, RestoreConflictPolicy conflictPolicy)
    {
        var issues = new List<TransferIssue>();
        var checkedDirectories = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var selected = mappings.ToDictionary(mapping => mapping.RootId, StringComparer.Ordinal);
        foreach (var file in manifest.Files)
        {
            if (!selected.TryGetValue(file.RootId, out var mapping) || mapping.ApplyRegistry) continue;
            var target = file.RelativePath.Length == 0 ? mapping.TargetPath : Path.Combine(mapping.TargetPath, file.RelativePath);
            Check(target, file.IsDirectory);
        }
        foreach (var mapping in mappings)
        {
            var root = manifest.Roots.FirstOrDefault(root => root.Id == mapping.RootId);
            if (root?.Source.Kind != AssociationKind.Registry) continue;
            if (mapping.ApplyRegistry) CheckRegistry(mapping.TargetPath, root.Source.RegistryView);
            else Check(mapping.TargetPath, false);
        }
        // Each operation creates a new directory under this root and writes its durable journal there.
        Check(Path.Combine(journalDirectory, ".arca-access-check"), false);
        return issues;

        void Check(string target, bool isDirectory)
        {
            try
            {
                if (!PathPolicy.IsLocalAbsolute(target)) throw new ArgumentException("恢复位置必须是本机完整路径。");
                target = Path.GetFullPath(target);
                var existingFile = File.Exists(target);
                if (isDirectory && Directory.Exists(target) || existingFile && conflictPolicy == RestoreConflictPolicy.KeepExisting) return;
                if (existingFile && (File.GetAttributes(target) & FileAttributes.ReadOnly) != 0)
                {
                    issues.Add(new("ReadOnlyTarget", target,
                        "目标文件为只读，覆盖会被 Windows 拒绝。请先核对原文件并选择保留，或自行确认后调整该文件属性；栖迁不会自动解除只读。"));
                    return;
                }
                var directory = Path.GetDirectoryName(target);
                var access = isDirectory ? AddDirectory : AddFile;
                while (directory is not null && !Directory.Exists(directory))
                { access |= AddDirectory; directory = Path.GetDirectoryName(directory); }
                if (directory is null) throw new DirectoryNotFoundException("找不到恢复位置所在的磁盘或上级目录。");
                var prior = checkedDirectories.GetValueOrDefault(directory);
                if ((prior & access) == access) return;
                checkedDirectories[directory] = prior | access;
                var error = DirectoryWriteError(directory, prior | access);
                if (error != 0)
                    issues.Add(new("TargetWriteAccessDenied", target,
                        $"Windows 拒绝在上级目录创建恢复内容：{directory}（Win32 {error}: {new Win32Exception(error).Message}）。请检查管理员权限、目录权限或安全软件的受控文件夹设置。"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException)
            { issues.Add(new("TargetAccessCheckFailed", target, "恢复位置权限检查失败：" + exception.Message)); }
        }

        void CheckRegistry(string target, string view)
        {
            try
            {
                RegistryDataStore.ValidatePath(target, allowMachineRegistry: true);
                var separator = target.IndexOf('\\');
                var hiveName = target[..separator];
                var subKey = target[(separator + 1)..];
                var hive = hiveName.Equals("HKCU", StringComparison.OrdinalIgnoreCase) ||
                    hiveName.Equals("HKEY_CURRENT_USER", StringComparison.OrdinalIgnoreCase) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
                var nativeView = view.Equals("Registry64", StringComparison.OrdinalIgnoreCase) ? RegistryView.Registry64 : RegistryView.Registry32;
                using var registry = RegistryKey.OpenBaseKey(hive, nativeView);
                while (true)
                {
                    using var readable = registry.OpenSubKey(subKey, writable: false);
                    if (readable is not null)
                    {
                        // Request only the rights needed for restoring values and creating subkeys.
                        // Opening the handle does not create any registry key or modify its data.
                        using var writable = registry.OpenSubKey(subKey, RegistryKeyPermissionCheck.ReadWriteSubTree,
                            RegistryRights.SetValue | RegistryRights.CreateSubKey);
                        if (writable is null) throw new UnauthorizedAccessException("无法打开目标应用注册表的可写句柄。");
                        break;
                    }
                    var parent = subKey.LastIndexOf('\\');
                    if (parent < 0) throw new UnauthorizedAccessException("无法确认注册表目标的可写上级分支。");
                    subKey = subKey[..parent];
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
            { issues.Add(new("RegistryWriteAccessDenied", target,
                $"应用注册表位置的写入权限检查失败。{exception.GetType().Name} (0x{exception.HResult:X8})：{exception.Message}。请检查管理员或应用子树权限；未修改注册表。")); }
        }
    }

    private static int DirectoryWriteError(string directory, uint access)
    {
        var native = directory.StartsWith(@"\\?\", StringComparison.Ordinal) ? directory : @"\\?\" + directory;
        using var handle = CreateFileW(native, access, 0x1 | 0x2 | 0x4, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        return handle.IsInvalid ? Marshal.GetLastWin32Error() : 0;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creationDisposition, uint flags, IntPtr template);
}
