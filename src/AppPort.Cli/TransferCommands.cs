using System.Text;
using System.Text.Json;
using AppPort.Core;

internal static class TransferCommands
{
    public static async Task<int> RunAsync(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
        try
        {
            if (args.Length < 2) throw new ArgumentException("缺少计划文件或备份包路径。");
            var command = args[0]; var source = args[1]; string? target = null;
            var flags = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 2; i < args.Length; i++)
            {
                if (args[i] == "--to" && target is null && i + 1 < args.Length) target = args[++i];
                else if (args[i] is "--closed" or "--encrypt" or "--ask-password" or "--replace" or "--map-user")
                {
                    if (!flags.Add(args[i])) throw new ArgumentException("参数重复。");
                }
                else throw new ArgumentException("未知或缺少值的参数：" + args[i]);
            }
            string[] allowed = command switch
            {
                "backup" => ["--closed", "--encrypt"],
                "verify" => ["--ask-password"],
                "restore" => ["--closed", "--ask-password", "--replace", "--map-user"],
                "rollback" => ["--closed"],
                _ => throw new ArgumentException("未知操作。")
            };
            if (flags.Except(allowed).Any() || command == "verify" && target is not null)
                throw new ArgumentException("此操作包含不适用的参数。使用 --help 查看用法。");
            var password = flags.Contains("--encrypt") || flags.Contains("--ask-password") ? ReadPassword() : null;
            if (command == "backup")
            {
                if (target is null) throw new ArgumentException("备份需要 --to 新文件.arca。");
                var plan = JsonSerializer.Deserialize<MigrationPlan>(await File.ReadAllTextAsync(source, cancellation.Token), RuleCatalog.JsonOptions)
                    ?? throw new InvalidDataException("计划为空。");
                if (plan.Kind != "AppPort.PreviewOnly") throw new InvalidDataException("不是受支持的计划清单。");
                var result = await new BackupEngine().BackupAsync(new BackupRequest
                {
                    Plan = plan, DestinationDirectory = target, CreateArchive = true, Password = password, ApplicationsClosed = flags.Contains("--closed")
                }, cancellationToken: cancellation.Token);
                Console.WriteLine($"{(result.CaptureComplete ? "已选范围备份并校验完成" : "备份不完整")}：{Path.GetFullPath(target)}");
                Console.WriteLine($"{result.Files.Count:N0} 条文件/目录记录；{result.Issues.Count} 条问题。");
                foreach (var issue in result.Issues) Console.Error.WriteLine($"[{issue.Code}] {issue.Path}：{issue.Message}");
                return result.CaptureComplete ? 0 : 2;
            }
            if (command == "verify")
            {
                using var bundle = await BundleStore.OpenAsync(source, password, cancellation.Token);
                await BundleStore.VerifyAsync(bundle, cancellationToken: cancellation.Token);
                Console.WriteLine($"数据完整性校验通过；源备份状态：{bundle.Manifest.State}。软件跨机可用性仍需验证。");
                return bundle.Manifest.CaptureComplete ? 0 : 2;
            }
            if (command == "rollback")
            {
                if (target is not null) throw new ArgumentException("回滚不接受 --to 参数。");
                if (!flags.Contains("--closed")) throw new ArgumentException("请先关闭相关软件，确认使用本机原始提取日志，再加 --closed 撤销。");
                var rollback = await RestoreRollback.RollbackExtractionAsync(source, cancellation.Token);
                Console.WriteLine($"{(rollback.Completed ? "本次提取的文件已撤销" : "撤销有待处理事项")}，已回滚 {rollback.FilesRolledBack:N0} 个项目。\n结果：{rollback.JournalPath}");
                foreach (var issue in rollback.Issues) Console.Error.WriteLine($"[{issue.Code}] {issue.Path}：{issue.Message}");
                return rollback.Completed ? 0 : 2;
            }
            if (target is null) throw new ArgumentException("恢复需要 --to 目录。");
            List<RestoreMapping> mappings;
            using (var bundle = await BundleStore.OpenAsync(source, password, cancellation.Token))
                mappings = RestorePlanner.CreateMappings(bundle.Manifest, target, flags.Contains("--map-user"));
            foreach (var mapping in mappings) Console.WriteLine($"恢复位置：{mapping.TargetPath}");
            var restored = await new RestoreEngine().RestoreAsync(new RestoreRequest
            {
                BundleDirectory = source, Password = password, Mappings = mappings,
                ApplicationsClosed = flags.Contains("--closed"),
                JournalDirectory = Path.Combine(Path.GetFullPath(target), "Arca-RestoreJournal"),
                ConflictPolicy = flags.Contains("--replace") ? RestoreConflictPolicy.ReplaceWithRollback : RestoreConflictPolicy.KeepExisting
            }, cancellationToken: cancellation.Token);
            Console.WriteLine($"{(restored.Completed ? "已选内容恢复完成" : "恢复有待处理事项")}，已恢复 {restored.RestoredFiles:N0} 个文件。\n日志：{restored.JournalPath}");
            foreach (var issue in restored.Issues) Console.Error.WriteLine($"[{issue.Code}] {issue.Path}：{issue.Message}");
            return restored.Completed ? 0 : 2;
        }
        catch (OperationCanceledException ex) { Console.Error.WriteLine("操作已取消。" + ex.Message); return 2; }
        catch (Exception ex) { Console.Error.WriteLine("操作未完成：" + ex.Message); return 1; }
    }

    private static string ReadPassword()
    {
        if (Console.IsInputRedirected) throw new InvalidOperationException("请在交互控制台或桌面界面输入密码；不接受明文密码参数。");
        Console.Write("备份密码：");
        var result = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (result.Length > 0) result.Length--; }
            else if (!char.IsControl(key.KeyChar)) result.Append(key.KeyChar);
        }
        Console.WriteLine();
        if (result.Length == 0) throw new ArgumentException("密码不能为空。");
        return result.ToString();
    }
}
