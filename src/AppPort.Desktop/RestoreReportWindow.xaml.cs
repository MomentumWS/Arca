using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace AppPort.Desktop;

public partial class RestoreReportWindow : Window
{
    public RestoreReportWindow(string report)
    {
        InitializeComponent();
        ReportText.Text = report;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(ReportText.Text); }
        catch (Exception ex) { MessageBox.Show(this, "无法复制报告：" + ex.Message, "恢复报告", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new SaveFileDialog { Title = "保存本次恢复报告", Filter = "文本报告 (*.txt)|*.txt",
                FileName = $"Arca-RestoreReport-{DateTime.Now:yyyyMMdd-HHmmss}.txt", DefaultExt = ".txt", AddExtension = true, OverwritePrompt = true };
            if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, ReportText.Text, new UTF8Encoding(true));
        }
        catch (Exception ex) { MessageBox.Show(this, "无法保存报告：" + ex.Message, "恢复报告", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
