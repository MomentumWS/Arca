using System.Diagnostics;

namespace AppPort.Core;

public static class SizeEstimator
{
    public static SizeEstimate Measure(string path, CancellationToken cancellationToken = default,
        int maxEntries = 30000, TimeSpan? timeBudget = null)
    {
        if (maxEntries < 1) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        cancellationToken.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        var budget = timeBudget ?? TimeSpan.FromSeconds(3);
        var stack = new Stack<string>();
        stack.Push(path);
        long bytes = 0, files = 0;
        var skipped = 0;
        var entries = 0;
        var limited = false;
        while (stack.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries >= maxEntries || timer.Elapsed >= budget) { limited = true; break; }
            entries++;
            try
            {
                // Probe the complete path before enumerating to avoid traversing ancestor junctions.
                var directoryProbe = FileProbe.Inspect(current, true);
                var fileProbe = directoryProbe.Status == Availability.Missing
                    ? FileProbe.Inspect(current, false) : directoryProbe;
                if (fileProbe.Status != Availability.Present) { skipped++; continue; }
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    bytes += new FileInfo(current).Length;
                    files++;
                    continue;
                }
                foreach (var child in Directory.EnumerateFileSystemEntries(current))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (stack.Count + entries >= maxEntries || timer.Elapsed >= budget) { limited = true; break; }
                    stack.Push(child);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { skipped++; }
        }
        var complete = !limited && skipped == 0;
        var note = complete ? "文件逻辑大小；未应用迁移排除规则，不能视为最终迁移包容量。" :
            $"估算不完整：{(limited ? "达到数量或时间上限；" : "")}跳过 {skipped} 项（权限、链接、云占位或不可访问）。不代表可备份容量。";
        return new(bytes, files, skipped, complete, note);
    }
}
