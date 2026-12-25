using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace AppPort.Desktop;

public partial class RestoreReportWindow : Window
{
    private readonly string _reportName;
    private readonly string _filePrefix;

    public RestoreReportWindow(string report, bool isBackup = false)
    {
        InitializeComponent();
        App.FitToWorkArea(this);
        _reportName = isBackup ? "备份报告" : "恢复报告";
        _filePrefix = isBackup ? "Arca-BackupReport" : "Arca-RestoreReport";
        Title = _reportName + " · 栖迁 Arca";
        ReportHeading.Text = "本次" + _reportName;
        if (isBackup) ReportHint.Text = "核对保存位置、备份范围和未完成的项目。";
        ReportText.Text = report;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(ReportText.Text);
            CopyReportButton.Content = "已复制";
        }
        catch (Exception ex) { MessageBox.Show(this, "无法复制报告：" + ex.Message, _reportName, MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog { Title = "保存本次" + _reportName, Filter = "文本报告 (*.txt)|*.txt",
                FileName = $"{_filePrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.txt", DefaultExt = ".txt", AddExtension = true, OverwritePrompt = true };
            if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, ReportText.Text, new UTF8Encoding(true));
        }
        catch (Exception ex) { MessageBox.Show(this, "无法保存报告：" + ex.Message, _reportName, MessageBoxButton.OK, MessageBoxImage.Information); }
    }
}
