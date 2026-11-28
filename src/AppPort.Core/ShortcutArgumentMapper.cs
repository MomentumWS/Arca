using System.Runtime.InteropServices;
using System.Text;

namespace AppPort.Core;

internal static class ShortcutArgumentMapper
{
    public static string Remap(string arguments, string applicationId, BackupManifest manifest,
        IReadOnlyList<RestoreMapping> mappings)
    {
        if (arguments.Length == 0) return arguments;
        var targets = mappings.ToDictionary(mapping => mapping.RootId, StringComparer.Ordinal);
        var prefixes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in manifest.Roots.Where(root => root.ApplicationId == applicationId && root.Source.Kind != AssociationKind.Registry))
        {
            if (!PathPolicy.IsLocalAbsolute(root.Source.Path) || !targets.TryGetValue(root.Id, out var mapping) ||
                !PathPolicy.IsLocalAbsolute(mapping.TargetPath)) continue;
            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Source.Path));
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mapping.TargetPath));
            if (prefixes.TryGetValue(source, out var previous) && !previous.Equals(target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("同一来源位置映射到了不同目标，无法确定快捷方式参数所需的路径。");
            prefixes[source] = target;
        }
        if (prefixes.Count == 0) return arguments;

        var ordered = prefixes.OrderByDescending(pair => pair.Key.Length).ToArray();
        var decoded = Decode(arguments);
        var expected = decoded.Select(Map).ToArray();
        if (expected.SequenceEqual(decoded, StringComparer.Ordinal)) return arguments;

        // Preserve untouched tokens and separators byte-for-byte. Only changed tokens
        // are quoted again; replacing raw text can split an unquoted path when the
        // destination contains spaces, or mistake spaces inside a path for boundaries.
        var output = new StringBuilder(arguments.Length);
        var tokenIndex = 0;
        for (var position = 0; position < arguments.Length;)
        {
            if (IsSeparator(arguments[position])) { output.Append(arguments[position++]); continue; }
            var start = position;
            var quoted = false;
            while (position < arguments.Length && (quoted || !IsSeparator(arguments[position])))
            {
                var slashes = 0;
                while (position < arguments.Length && arguments[position] == '\\') { slashes++; position++; }
                if (position == arguments.Length) break;
                if (arguments[position] == '"')
                {
                    if (slashes % 2 == 0)
                    {
                        if (quoted && position + 1 < arguments.Length && arguments[position + 1] == '"') position++;
                        else quoted = !quoted;
                    }
                    position++;
                }
                else if (quoted || !IsSeparator(arguments[position])) position++;
            }
            var raw = arguments[start..position];
            var token = Decode(raw);
            if (tokenIndex >= decoded.Length || token.Length != 1 || token[0] != decoded[tokenIndex])
                throw new InvalidDataException("快捷方式参数的引用方式无法可靠迁移，请检查原入口参数。");
            output.Append(expected[tokenIndex] == decoded[tokenIndex] ? raw : Quote(expected[tokenIndex]));
            tokenIndex++;
        }
        var result = output.ToString();
        if (result.Length > 32767) throw new InvalidDataException("迁移后的快捷方式参数超出 Windows 长度限制。");
        if (tokenIndex != decoded.Length || !Decode(result).SequenceEqual(expected, StringComparer.Ordinal))
            throw new InvalidDataException("快捷方式参数迁移后含义不一致，未创建入口。");
        return result;

        string Map(string value)
        {
            // An argument is either a path itself or a key=path value. Do not rewrite
            // paths embedded in prose, another URI, or a different directory name.
            var equals = value.IndexOf('=');
            foreach (var start in equals >= 0 && !PathPolicy.IsLocalAbsolute(value) ? new[] { 0, equals + 1 } : new[] { 0 })
            foreach (var pair in ordered)
            {
                if (value.Length < start + pair.Key.Length ||
                    !value.AsSpan(start, pair.Key.Length).Equals(pair.Key, StringComparison.OrdinalIgnoreCase)) continue;
                var end = start + pair.Key.Length;
                if (end < value.Length && value[end] is not ('\\' or '/')) continue;
                return value[..start] + pair.Value + value[end..];
            }
            return value;
        }
    }

    private static bool IsSeparator(char character) => character is ' ' or '\t';

    private static string Quote(string value)
    {
        var result = new StringBuilder().Append('"');
        var slashes = 0;
        foreach (var character in value)
        {
            if (character == '\\') { slashes++; continue; }
            result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
            result.Append(character);
            slashes = 0;
        }
        // Trailing backslashes must not escape the closing quote.
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static string[] Decode(string arguments)
    {
        // argv[0] has different parsing rules. A fixed dummy executable makes all
        // shortcut arguments use the normal Windows quote/backslash rules.
        var pointer = CommandLineToArgvW("Arca.exe " + arguments, out var count);
        if (pointer == IntPtr.Zero) throw new InvalidDataException("无法解析 Windows 快捷方式参数。");
        try
        {
            var values = new string[count - 1];
            for (var index = 1; index < count; index++)
                values[index - 1] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, index * IntPtr.Size))!;
            return values;
        }
        finally { LocalFree(pointer); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
