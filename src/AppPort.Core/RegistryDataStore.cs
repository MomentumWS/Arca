using Microsoft.Win32;
using System.Security;
using System.Text.Json;

namespace AppPort.Core;

/// <summary>Captures logical application settings without expanding environment variables.</summary>
public static class RegistryDataStore
{
    public const long MaximumSnapshotBytes = 64L * 1024 * 1024;
    private const int MaximumKeys = 100_000;
    private const int MaximumValues = 1_000_000;
    private static readonly string[] BlockedBranches =
    [
        "Classes", "Policies", "Clients", "RegisteredApplications", "WOW6432Node",
        @"Microsoft\Windows", @"Microsoft\Windows NT", @"Microsoft\Command Processor",
        @"Microsoft\Active Setup", @"Microsoft\Windows Script Host", @"Microsoft\PowerShell",
        @"Microsoft\.NETFramework"
    ];
    private static readonly HashSet<string> VendorOnlyRoots = new(StringComparer.OrdinalIgnoreCase)
    { "Microsoft", "Adobe", "Autodesk", "Google", "Mozilla", "JetBrains", "Windows", "Windows NT" };

    public static RegistrySnapshot Capture(string rootPath, string view, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = new RegistrySnapshot { RootPath = rootPath, View = view };
        RegistryHive hive;
        string subKey;
        RegistryView registryView;
        try
        {
            ValidatePath(rootPath, allowMachineRegistry: true);
            (hive, subKey) = ParseRoot(rootPath);
            registryView = ParseView(view);
        }
        catch (Exception exception) when (exception is ArgumentException or UnauthorizedAccessException or InvalidDataException)
        {
            snapshot.Issues.Add(new("RegistryPathRejected", rootPath, exception.Message));
            return snapshot;
        }

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, registryView);
            using var source = baseKey.OpenSubKey(subKey, writable: false);
            if (source is null)
            {
                snapshot.Issues.Add(new("RegistryMissing", rootPath, "源注册表键不存在，未捕获该项目。"));
                return snapshot;
            }
            var pending = new Stack<(string RelativePath, int Depth)>();
            pending.Push(("", 0));
            var valueCount = 0;
            while (pending.TryPop(out var item))
            {
                token.ThrowIfCancellationRequested();
                if (snapshot.Keys.Count >= MaximumKeys)
                {
                    snapshot.Issues.Add(new("RegistryEnumerationLimit", rootPath, "注册表键数量达到安全上限，快照不完整。"));
                    break;
                }
                var displayPath = Combine(rootPath, item.RelativePath);
                RegistryKey? child = null;
                try
                {
                    ValidateRelativePath(item.RelativePath);
                    var current = item.RelativePath.Length == 0 ? source : (child = source.OpenSubKey(item.RelativePath, writable: false));
                    if (current is null)
                    {
                        snapshot.Issues.Add(new("RegistryMissing", displayPath, "读取期间注册表键已不存在。"));
                        continue;
                    }
                    var values = new List<RegistryValueData>();
                    // Preserve empty keys even if their value or child enumeration later fails.
                    snapshot.Keys.Add(new(item.RelativePath, values));
                    try
                    {
                        foreach (var name in current.GetValueNames())
                        {
                            token.ThrowIfCancellationRequested();
                            if (++valueCount > MaximumValues)
                            {
                                snapshot.Issues.Add(new("RegistryEnumerationLimit", displayPath, "注册表值数量达到安全上限，快照不完整。"));
                                return snapshot;
                            }
                            try
                            {
                                ValidateValueName(name);
                                var kind = current.GetValueKind(name);
                                if (!SupportedKind(kind))
                                {
                                    snapshot.Issues.Add(new("RegistryUnsupportedKind", ValuePath(displayPath, name), $"不支持的注册表值类型：{kind}。"));
                                    continue;
                                }
                                token.ThrowIfCancellationRequested();
                                var value = current.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                                if (value is null) throw new IOException("读取期间注册表值消失或无法取得。" );
                                var json = JsonSerializer.Serialize(value, value.GetType());
                                var captured = new RegistryValueData(name, kind.ToString(), json);
                                // Verify that the encoded form can be restored before treating it as captured.
                                _ = DecodeValue(captured);
                                values.Add(captured);
                            }
                            catch (Exception exception) when (ReadFailure(exception))
                            {
                                snapshot.Issues.Add(new("RegistryValueReadFailed", ValuePath(displayPath, name),
                                    $"注册表值读取失败或数据类型不受支持：{exception.GetType().Name}。"));
                            }
                        }
                    }
                    catch (Exception exception) when (ReadFailure(exception))
                    { snapshot.Issues.Add(new("RegistryValueEnumerationFailed", displayPath, $"无法完整枚举注册表值：{exception.GetType().Name}。")); }

                    try
                    {
                        foreach (var name in current.GetSubKeyNames())
                        {
                            token.ThrowIfCancellationRequested();
                            var relative = Combine(item.RelativePath, name);
                            if (item.Depth >= 511)
                            {
                                snapshot.Issues.Add(new("RegistryDepthLimit", Combine(rootPath, relative), "注册表嵌套深度达到安全上限，未捕获该子树。"));
                                continue;
                            }
                            pending.Push((relative, item.Depth + 1));
                        }
                    }
                    catch (Exception exception) when (ReadFailure(exception))
                    { snapshot.Issues.Add(new("RegistryKeyEnumerationFailed", displayPath, $"无法完整枚举注册表子键：{exception.GetType().Name}。")); }
                }
                catch (Exception exception) when (ReadFailure(exception))
                { snapshot.Issues.Add(new("RegistryKeyReadFailed", displayPath, $"注册表键读取失败：{exception.GetType().Name}。")); }
                finally { child?.Dispose(); }
            }
        }
        catch (Exception exception) when (ReadFailure(exception))
        { snapshot.Issues.Add(new("RegistryReadFailed", rootPath, $"源注册表无法完整读取：{exception.GetType().Name}。")); }
        return snapshot;
    }

    /// <summary>Validates the entire snapshot and target without writing any registry data.</summary>
    public static void ValidateSnapshot(RegistrySnapshot snapshot, string targetRoot, string view,
        bool allowMachineRegistry = false) => _ = Prepare(snapshot, targetRoot, view, allowMachineRegistry);

    public static void Apply(RegistrySnapshot snapshot, string targetRoot, string view, bool allowMachineRegistry,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var prepared = Prepare(snapshot, targetRoot, view, allowMachineRegistry, token);
        var (hive, subKey) = ParseRoot(targetRoot);
        var registryView = ParseView(view);
        token.ThrowIfCancellationRequested();
        using var baseKey = RegistryKey.OpenBaseKey(hive, registryView);
        using var target = baseKey.CreateSubKey(subKey, writable: true)
            ?? throw new IOException("无法打开目标软件注册表键进行写入。" );
        foreach (var key in prepared)
        {
            token.ThrowIfCancellationRequested();
            RegistryKey? child = null;
            try
            {
                var current = key.RelativePath.Length == 0 ? target :
                    (child = target.CreateSubKey(key.RelativePath, writable: true)
                        ?? throw new IOException("无法创建目标注册表子键。"));
                foreach (var value in key.Values)
                {
                    token.ThrowIfCancellationRequested();
                    current.SetValue(value.Name, value.Data, value.Kind);
                }
            }
            finally { child?.Dispose(); }
        }
    }

    public static void VerifyApplied(RegistrySnapshot expected, string targetRoot, string view,
        bool allowMachineRegistry, CancellationToken token = default) =>
        _ = ReadVerified(expected, targetRoot, view, allowMachineRegistry, token);

    internal static RegistrySnapshot ReadVerified(RegistrySnapshot expected, string targetRoot, string view,
        bool allowMachineRegistry, CancellationToken token)
    {
        ValidatePath(targetRoot, allowMachineRegistry);
        var actual = Capture(targetRoot, view, token);
        var errors = actual.Issues.Where(issue => issue.Level == TransferIssueLevel.Error).ToList();
        if (errors.Count > 0) throw new IOException("写入后无法完整读取目标注册表：" + string.Join("；", errors.Select(issue => issue.Message)));
        var keys = actual.Keys.ToDictionary(key => key.RelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (var expectedKey in expected.Keys)
        {
            if (!keys.TryGetValue(expectedKey.RelativePath, out var actualKey))
                throw new IOException("写入后缺少注册表键：" + Combine(targetRoot, expectedKey.RelativePath));
            var values = actualKey.Values.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var expectedValue in expectedKey.Values)
            {
                if (!values.TryGetValue(expectedValue.Name, out var actualValue) ||
                    !actualValue.Kind.Equals(expectedValue.Kind, StringComparison.OrdinalIgnoreCase) ||
                    actualValue.DataJson != expectedValue.DataJson)
                    throw new IOException("写入后注册表值与备份不一致：" + ValuePath(Combine(targetRoot, expectedKey.RelativePath), expectedValue.Name));
            }
        }
        return actual;
    }

    internal static bool IsMissing(RegistrySnapshot snapshot) =>
        snapshot.Keys.Count == 0 && snapshot.Issues.Count == 1 &&
        snapshot.Issues[0].Code == "RegistryMissing" &&
        snapshot.Issues[0].Path.Equals(snapshot.RootPath, StringComparison.OrdinalIgnoreCase);

    // Enumeration order is not guaranteed. Compare all typed values and empty keys,
    // including those that existed locally before the restore.
    internal static bool SameState(RegistrySnapshot expected, RegistrySnapshot actual)
    {
        if (!string.Equals(expected.RootPath, actual.RootPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(expected.View, actual.View, StringComparison.OrdinalIgnoreCase)) return false;
        if (IsMissing(expected)) return IsMissing(actual);
        if (expected.Issues.Count > 0 || actual.Issues.Count > 0 ||
            expected.Keys.Count == 0 || expected.Keys.Count != actual.Keys.Count) return false;
        var keys = actual.Keys.ToDictionary(key => key.RelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (var key in expected.Keys)
        {
            if (!keys.TryGetValue(key.RelativePath, out var other) || key.Values.Count != other.Values.Count) return false;
            var values = other.Values.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var value in key.Values)
                if (!values.TryGetValue(value.Name, out var current) ||
                    current.Kind != value.Kind || current.DataJson != value.DataJson) return false;
        }
        return true;
    }

    // Only the original state plus the planned writes can be attributed to Arca.
    // Do not include unrelated, concurrent changes in the undo snapshot.
    internal static RegistrySnapshot ExpectedMerge(RegistrySnapshot previous, RegistrySnapshot changes)
    {
        var merged = previous.Keys.ToDictionary(key => key.RelativePath,
            key => key.Values.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        foreach (var key in changes.Keys)
        {
            if (!merged.TryGetValue(key.RelativePath, out var values))
                merged[key.RelativePath] = values = new(StringComparer.OrdinalIgnoreCase);
            foreach (var value in key.Values) values[value.Name] = value;
        }
        return new RegistrySnapshot
        {
            RootPath = previous.RootPath, View = previous.View,
            Keys = merged.Select(pair => new RegistryKeyData(pair.Key, [.. pair.Value.Values])).ToList()
        };
    }

    internal static void UndoMerge(RegistrySnapshot previous, RegistrySnapshot applied,
        bool allowMachineRegistry, CancellationToken token)
    {
        var path = applied.RootPath;
        var view = applied.View;
        ValidateSnapshot(applied, path, view, allowMachineRegistry);
        if (!string.Equals(previous.RootPath, path, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.View, view, StringComparison.OrdinalIgnoreCase) ||
            applied.Issues.Count > 0 || previous.Issues.Count > 0 && !IsMissing(previous))
            throw new InvalidDataException("撤销快照不完整或目标不一致。");
        if (!IsMissing(previous)) ValidateSnapshot(previous, path, view, allowMachineRegistry);
        if (!SameState(applied, Capture(path, view, token))) throw new IOException("准备撤销期间注册表发生变化，已停止。");
        if (!IsMissing(previous)) Apply(previous, path, view, allowMachineRegistry, token);

        var original = previous.Keys.ToDictionary(key => key.RelativePath, StringComparer.OrdinalIgnoreCase);
        var (hive, subKey) = ParseRoot(path);
        using var baseKey = RegistryKey.OpenBaseKey(hive, ParseView(view));
        // Work from leaves up. Never delete a subtree or an unrecognized value.
        foreach (var key in applied.Keys.OrderByDescending(item => item.RelativePath.Length))
        {
            token.ThrowIfCancellationRequested();
            var target = Combine(subKey, key.RelativePath);
            var existed = original.TryGetValue(key.RelativePath, out var prior);
            var names = prior?.Values.Select(value => value.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using (var current = baseKey.OpenSubKey(target, writable: true)
                ?? throw new IOException("撤销期间目标注册表键已消失。"))
            {
                foreach (var value in key.Values)
                {
                    if (names?.Contains(value.Name) == true) continue;
                    var data = current.GetValue(value.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (data is null || current.GetValueKind(value.Name).ToString() != value.Kind ||
                        JsonSerializer.Serialize(data, data.GetType()) != value.DataJson)
                        throw new IOException("撤销期间发现新的注册表修改，已保留该值。");
                    current.DeleteValue(value.Name);
                }
                if (!existed && (current.ValueCount != 0 || current.SubKeyCount != 0))
                    throw new IOException("新增注册表键中还有其他内容，已保留。");
            }
            if (!existed) baseKey.DeleteSubKey(target, throwOnMissingSubKey: true);
        }
        if (!SameState(previous, Capture(path, view, token)))
            throw new IOException("撤销后回读注册表与原快照不一致，请核对设置。");
    }

    public static void DeleteBranch(string targetRoot, string view, bool allowMachineRegistry,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ValidatePath(targetRoot, allowMachineRegistry);
        var (hive, subKey) = ParseRoot(targetRoot);
        var registryView = ParseView(view);
        using var baseKey = RegistryKey.OpenBaseKey(hive, registryView);
        baseKey.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
    }

    public static void ValidatePath(string path, bool allowMachineRegistry = false)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || path.Contains('/') ||
            path.StartsWith('\\') || path.EndsWith('\\'))
            throw new ArgumentException("注册表路径必须是明确的软件子树路径。", nameof(path));
        var parts = path.Split('\\');
        if (parts.Length < 3 || parts.Any(part => part.Length == 0 || part is "." or "..") ||
            !parts[1].Equals("Software", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(@"仅允许 HKCU 或 HKLM\Software 下的具体应用子树。", nameof(path));
        var hive = ParseHive(parts[0]);
        if (hive == RegistryHive.LocalMachine && !allowMachineRegistry)
            throw new UnauthorizedAccessException("目标是机器级注册表；需要明确允许机器级设置且具备系统写入权限。");
        ValidateRelativePath(string.Join('\\', parts.Skip(1)));
        var appPath = string.Join('\\', parts.Skip(2));
        if (BlockedBranches.Any(blocked => IsBranch(appPath, blocked)) ||
            (parts.Length == 3 && VendorOnlyRoots.Contains(parts[2])))
            throw new ArgumentException("目标属于系统、策略、自动执行区域或泛发布者根目录，不能作为应用恢复目标。", nameof(path));
    }

    /// <summary>Normalizes hive aliases and views for detecting overlapping application targets.</summary>
    public static string CanonicalTargetIdentity(string path, string view)
    {
        ValidatePath(path, allowMachineRegistry: true);
        var (hive, subKey) = ParseRoot(path);
        var registryView = ParseView(view);
        // Allowed HKCU\Software branches are shared across WOW64 views (Classes is blocked).
        // On a 32-bit OS the 64-bit view flag does not identify a separate data store.
        var logicalView = hive == RegistryHive.CurrentUser ? "Shared" :
            (Environment.Is64BitOperatingSystem ? registryView : RegistryView.Registry32).ToString();
        return hive + "|" + logicalView + "\\" + subKey;
    }

    private static List<PreparedKey> Prepare(RegistrySnapshot snapshot, string targetRoot, string view, bool allowMachineRegistry,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ValidatePath(targetRoot, allowMachineRegistry);
        ValidatePath(snapshot.RootPath, allowMachineRegistry: true);
        _ = ParseView(view);
        _ = ParseView(snapshot.View);
        if (snapshot.Keys is null || snapshot.Keys.Count == 0 || snapshot.Keys.Count > MaximumKeys)
            throw new InvalidDataException("注册表快照没有可恢复键，或键数量超过安全上限。" );
        var keyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prepared = new List<PreparedKey>();
        var valueCount = 0;
        foreach (var key in snapshot.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (key is null || key.Values is null) throw new InvalidDataException("注册表键结构不合法。" );
            ValidateRelativePath(key.RelativePath);
            if (!keyPaths.Add(key.RelativePath)) throw new InvalidDataException("注册表快照包含重复的键路径。" );
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var values = new List<PreparedValue>();
            foreach (var value in key.Values)
            {
                token.ThrowIfCancellationRequested();
                if (++valueCount > MaximumValues) throw new InvalidDataException("注册表值数量超过安全上限。" );
                if (value is null) throw new InvalidDataException("注册表值结构不合法。" );
                ValidateValueName(value.Name);
                if (!names.Add(value.Name)) throw new InvalidDataException("注册表快照包含重复的值名称。" );
                values.Add(DecodeValue(value));
            }
            prepared.Add(new(key.RelativePath, values));
        }
        return prepared;
    }

    private static PreparedValue DecodeValue(RegistryValueData value)
    {
        if (value.Kind is null || !Enum.TryParse<RegistryValueKind>(value.Kind, ignoreCase: true, out var kind) ||
            !SupportedKind(kind) || value.DataJson is null)
            throw new InvalidDataException("注册表值类型或 JSON 数据不合法。" );
        try
        {
            using var document = JsonDocument.Parse(value.DataJson, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            object data = kind switch
            {
                RegistryValueKind.String or RegistryValueKind.ExpandString when root.ValueKind == JsonValueKind.String
                    => root.GetString()!,
                RegistryValueKind.Binary or RegistryValueKind.None when root.ValueKind == JsonValueKind.String
                    => root.GetBytesFromBase64(),
                RegistryValueKind.MultiString when root.ValueKind == JsonValueKind.Array
                    => root.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
                        ? item.GetString()! : throw new InvalidDataException("多字符串注册表数据包含非字符串元素。" )).ToArray(),
                RegistryValueKind.DWord when root.ValueKind == JsonValueKind.Number => ReadDWord(root),
                RegistryValueKind.QWord when root.ValueKind == JsonValueKind.Number => ReadQWord(root),
                _ => throw new InvalidDataException("注册表值 JSON 与声明的类型不一致。" )
            };
            return new(value.Name, kind, data);
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException or InvalidOperationException)
        { throw new InvalidDataException("注册表值 JSON 无法转换为声明的类型。", exception); }
    }

    private static int ReadDWord(JsonElement value) => value.TryGetInt32(out var signed) ? signed :
        value.TryGetUInt32(out var unsigned) ? unchecked((int)unsigned) : throw new InvalidDataException("DWORD 数值超出 32 位范围。" );
    private static long ReadQWord(JsonElement value) => value.TryGetInt64(out var signed) ? signed :
        value.TryGetUInt64(out var unsigned) ? unchecked((long)unsigned) : throw new InvalidDataException("QWORD 数值超出 64 位范围。" );

    private static bool SupportedKind(RegistryValueKind kind) => kind is RegistryValueKind.String or RegistryValueKind.ExpandString or
        RegistryValueKind.Binary or RegistryValueKind.MultiString or RegistryValueKind.DWord or RegistryValueKind.QWord or RegistryValueKind.None;

    private static void ValidateValueName(string name)
    {
        if (name is null || name.Contains('\0') || name.Length > 16383)
            throw new InvalidDataException("注册表值名称不合法。" );
    }

    private static void ValidateRelativePath(string path)
    {
        if (path is null || path.Length > 32767 || path.Contains('\0') || path.Contains('/') ||
            (path.Length > 0 && path.Split('\\').Any(part => part.Length == 0 || part.Length > 255 || part is "." or "..")))
            throw new InvalidDataException("注册表相对路径不合法或超出边界。" );
    }

    private static RegistryView ParseView(string view) => view?.ToUpperInvariant() switch
    {
        "REGISTRY32" => RegistryView.Registry32,
        "REGISTRY64" => RegistryView.Registry64,
        _ => throw new ArgumentException("必须明确指定 Registry32 或 Registry64 逻辑视图。", nameof(view))
    };

    private static RegistryHive ParseHive(string hive) => hive.ToUpperInvariant() switch
    {
        "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
        "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
        _ => throw new ArgumentException("仅支持 HKCU 和 HKLM 应用设置。", nameof(hive))
    };

    private static (RegistryHive Hive, string SubKey) ParseRoot(string path)
    {
        var separator = path.IndexOf('\\');
        return (ParseHive(path[..separator]), path[(separator + 1)..]);
    }
    private static bool IsBranch(string path, string root) => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    private static string Combine(string parent, string child) => parent.Length == 0 ? child : child.Length == 0 ? parent : parent + "\\" + child;
    private static string ValuePath(string key, string name) => $"{key} [{(name.Length == 0 ? "默认值" : name)}]";
    private static bool ReadFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or SecurityException or
        ArgumentException or InvalidDataException or JsonException or InvalidOperationException or NotSupportedException;
    private sealed record PreparedValue(string Name, RegistryValueKind Kind, object Data);
    private sealed record PreparedKey(string RelativePath, List<PreparedValue> Values);
}
