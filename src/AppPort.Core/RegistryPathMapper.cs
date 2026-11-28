using System.Text.Json;

namespace AppPort.Core;

public static class RegistryPathMapper
{
    // Only path prefixes belonging to captured and selected file roots are relocated.
    // Binary settings, arbitrary text and references to uncaptured data stay intact.
    public static RegistrySnapshot Remap(RegistrySnapshot snapshot, string applicationId, BackupManifest manifest,
        IReadOnlyList<RestoreMapping> mappings, out int changedValues)
    {
        var targets = mappings.ToDictionary(mapping => mapping.RootId);
        var prefixes = manifest.Roots.Where(root => root.ApplicationId == applicationId && root.Source.Kind != AssociationKind.Registry &&
                PathPolicy.IsLocalAbsolute(root.Source.Path) && targets.TryGetValue(root.Id, out var mapping) && PathPolicy.IsLocalAbsolute(mapping.TargetPath))
            .Select(root => (Source: Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Source.Path)), Target: Path.GetFullPath(targets[root.Id].TargetPath)))
            .OrderByDescending(pair => pair.Source.Length).ToList();
        changedValues = 0;
        var keys = new List<RegistryKeyData>();
        foreach (var key in snapshot.Keys)
        {
            var values = new List<RegistryValueData>();
            foreach (var value in key.Values)
            {
                string? rewritten = null;
                if (value.Kind is "String" or "ExpandString")
                {
                    var text = JsonSerializer.Deserialize<string>(value.DataJson) ?? throw new InvalidDataException("字符串注册表数据为空。");
                    var mapped = Map(text);
                    if (mapped != text) rewritten = JsonSerializer.Serialize(mapped);
                }
                else if (value.Kind == "MultiString")
                {
                    var strings = JsonSerializer.Deserialize<string[]>(value.DataJson) ?? throw new InvalidDataException("多字符串注册表数据为空。");
                    var mapped = strings.Select(Map).ToArray();
                    if (!mapped.SequenceEqual(strings)) rewritten = JsonSerializer.Serialize(mapped);
                }
                values.Add(rewritten is null ? value : value with { DataJson = rewritten });
                if (rewritten is not null) changedValues++;
            }
            keys.Add(key with { Values = values });
        }
        return snapshot with { Keys = keys };

        string Map(string text)
        {
            var start = text.StartsWith('"') ? 1 : 0;
            foreach (var pair in prefixes)
            {
                if (text.Length < start + pair.Source.Length || !text.AsSpan(start, pair.Source.Length).Equals(pair.Source, StringComparison.OrdinalIgnoreCase)) continue;
                var end = start + pair.Source.Length;
                if (end < text.Length && text[end] is not ('\\' or '/' or '"')) continue;
                return text[..start] + pair.Target + text[end..];
            }
            return text;
        }
    }
}
