using System.Text;
using AppPort.Core;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 0 || args[0] is "--help" or "-h")
{
    var version = typeof(BackupEngine).Assembly.GetName().Version?.ToString(3) ?? "1.2.0";
    Console.WriteLine($"栖迁 Arca {version} · 软件迁移与数据保全\n用法：Arca.Cli scan|demo [--output 路径.json]\n      Arca.Cli rules\n      Arca.Cli backup 计划.json --to 新包.arca --closed [--encrypt]\n      Arca.Cli verify 包.arca [--ask-password]\n      Arca.Cli restore 包.arca --to 恢复目录 --closed [--ask-password] [--replace] [--map-user]\n      Arca.Cli rollback <本次提取的 restore-journal.json 路径> --closed\nscan 导出计划清单；backup 创建含数据的备份；verify 校验；restore 按映射恢复；rollback 仅撤销 CLI 提取目录内的文件，保留后来修改的内容。\n--closed 表示相关软件已关闭。Ctrl+C 取消。密码仅在交互控制台输入，不写入参数或日志。");
    return 0;
}
if (args[0] is "backup" or "restore" or "verify" or "rollback") return await TransferCommands.RunAsync(args);
if (args.Length == 1 && args[0] == "rules")
{
    var catalog = new RuleCatalog();
    foreach (var rule in catalog.Rules.OrderBy(rule => rule.DisplayName.Length > 0 ? rule.DisplayName : rule.Id))
        Console.WriteLine($"{(rule.DisplayName.Length > 0 ? rule.DisplayName : rule.Id)} · {rule.Id}@{rule.Version} · {rule.Locations.Count} 个位置模板 · 仅发现");
    foreach (var warning in catalog.Warnings) Console.Error.WriteLine(warning);
    Console.WriteLine($"共 {catalog.Rules.Count} 条位置规则；尚未完成迁移验证。");
    return catalog.Warnings.Count == 0 ? 0 : 1;
}
if (args[0] is not ("scan" or "demo") || (args.Length != 1 && (args.Length != 3 || args[1] != "--output" || string.IsNullOrWhiteSpace(args[2]))))
{
    Console.Error.WriteLine("参数无效。使用 --help 查看用法。");
    return 1;
}
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    var snapshot = args[0] == "demo" ? DemoData.Create() : await new InventoryScanner().ScanAsync(cancellationToken: cancellation.Token);
    var associations = snapshot.Applications.SelectMany(app => app.Associations).ToList();
    Console.WriteLine($"{(snapshot.IsDemo ? "示例" : "本机")}扫描完成：{snapshot.Applications.Count} 条软件记录，{associations.Count} 个关联位置。");
    Console.WriteLine($"位置存在 {associations.Count(a => a.Availability == Availability.Present)} 项；名称候选 {associations.Count(a => a.EvidenceKind == EvidenceKind.NameCandidate)} 项；扫描提示 {snapshot.Warnings.Count} 条。");
    Console.WriteLine($"专用规则命中 {snapshot.Applications.Count(app => app.RuleIds.Count > 0)} 条软件记录；未找到 {associations.Count(a => a.Availability == Availability.Missing)} 项；跳过或不可访问 {associations.Count(a => a.Availability is Availability.Skipped or Availability.Inaccessible)} 项。");
    Console.WriteLine(snapshot.Scope);
    if (args.Length == 3)
    {
        var selections = snapshot.Applications.Select(app => new PlanSelection(app,
            app.Associations.Where(a => a.Suggested && a.Availability == Availability.Present).Select(a => a.Id).ToArray()));
        var plan = ReportWriter.CreatePlan(snapshot, selections);
        await ReportWriter.SavePlanAsync(args[2], plan, cancellation.Token);
        Console.WriteLine($"已导出计划：{Path.GetFullPath(args[2])}\n仅纳入建议且存在的关联项；计划不含备份数据，不能恢复。");
    }
    else if (snapshot.Warnings.Count > 0)
        Console.WriteLine("部分位置未扫描；在桌面界面或导出报告中查看提示。");
    return 0;
}
catch (OperationCanceledException) { Console.Error.WriteLine("操作已取消。"); return 2; }
catch (Exception ex) { Console.Error.WriteLine($"操作失败：{ex.Message}"); return 1; }
