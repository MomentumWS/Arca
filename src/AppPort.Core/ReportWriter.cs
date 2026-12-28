using System.Text.Json;

namespace AppPort.Core;

public static class ReportWriter
{
    public static MigrationPlan CreateSuggestedPlan(ScanSnapshot snapshot)
    {
        var selections = snapshot.Applications.Select(app => new PlanSelection(app,
            app.Associations.Where(item => item.IsRecommended).Select(item => item.Id).ToArray()))
            .Where(selection => selection.AssociationIds.Count > 0);
        return CreatePlan(snapshot, selections);
    }

    public static MigrationPlan CreatePlan(ScanSnapshot snapshot, IEnumerable<PlanSelection> selections)
    {
        var applications = new List<PlanApplication>();
        foreach (var group in selections.GroupBy(s => s.Assessment.App.Id))
        {
            var assessment = snapshot.Applications.FirstOrDefault(a => a.App.Id == group.Key)
                ?? throw new ArgumentException("选择的软件不属于当前扫描结果。", nameof(selections));
            var ids = group.SelectMany(s => s.AssociationIds).ToHashSet(StringComparer.Ordinal);
            if (ids.Except(assessment.Associations.Select(a => a.Id)).Any())
                throw new ArgumentException("选择了未知的关联项。", nameof(selections));
            applications.Add(new(
                assessment.App, assessment.Strategy, false, assessment.Notes,
                assessment.Associations.Where(a => ids.Contains(a.Id) && a.Availability == Availability.Present).ToList())
                { RuleIds = [.. assessment.RuleIds] });
        }
        return new MigrationPlan
        {
            ScannedAt = snapshot.CreatedAt, IsDemo = snapshot.IsDemo,
            Applications = applications, Warnings = [.. snapshot.Warnings, snapshot.Scope,
                "报告记录源电脑实际路径，跨电脑恢复时仍需要用户和目录映射。",
                "体积估算不等于备份；此文件不包含任何已备份内容。"]
        };
    }

    public static async Task SavePlanAsync(string path, MigrationPlan plan, CancellationToken cancellationToken = default)
    {
        path = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(path) ?? throw new ArgumentException("报告路径无效。");
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, $".appport-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await JsonSerializer.SerializeAsync(stream, plan, RuleCatalog.JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
