using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using MechrevoLite;

using L_Mechrevo.WpfP0.Resources;
namespace L_Mechrevo.WpfP0;

public partial class FeedbackWindow : Window
{
    private readonly OriginalStyleWindow _owner;
    private string _model = "";

    public FeedbackWindow(OriginalStyleWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        UploadButton.Content = WpfStrings.L("上传诊断包", "Upload pack");
        VersionText.Text = "L-Mechrevo " + L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion;
        try
        {
            string model = L_Mechrevo.WpfP0.Services.WpfBackend.Hw?.Capabilities.Model ?? "";
            _model = model;
            DeviceText.Text = WpfStrings.FeedbackWindow_xaml_Text + (string.IsNullOrWhiteSpace(model) ? WpfStrings.CommonUnknown : model)
                + "\n" + WpfStrings.FeedbackSystemLabel + Environment.OSVersion.VersionString;
        }
        catch
        {
            DeviceText.Text = WpfStrings.FeedbackWindow_xaml_Text_2 + Environment.OSVersion.VersionString;
        }
    }

    private string BuildInfo()
    {
        string info = "L-Mechrevo " + L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion + "\n" + DeviceText.Text;
        try
        {
            info += string.Format(WpfStrings.FeedbackGcuLineFormat,
                L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected ? WpfStrings.FeedbackConnected : WpfStrings.FeedbackDisconnected,
                L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda ? WpfStrings.FeedbackYes : WpfStrings.FeedbackNo,
                L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu ? WpfStrings.FeedbackYes : WpfStrings.FeedbackNo);
        }
        catch
        {
        }
        return info;
    }

    private void CopyInfo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BuildInfo());
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_3;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_4 + ex.Message;
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_5;
            await _owner.ExportDiagnosticPackForFeedbackAsync();
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_6;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_7 + ex.Message;
        }
    }

    private async void Upload_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? path = await _owner.ExportDiagnosticPackForUploadAsync();
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }
            FileInfo info = new(path);
            if (info.Length <= 0 || info.Length > 50L * 1024 * 1024)
            {
                StatusText.Text = WpfStrings.L("诊断包超过 50 MB，未上传。", "Diagnostic pack is larger than 50 MB; not uploaded.");
                return;
            }

            StatusText.Text = WpfStrings.L("正在上传诊断包…", "Uploading diagnostic pack…");
            using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
            using MultipartFormDataContent form = new();
            form.Add(new StringContent(L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion ?? ""), "ver");
            form.Add(new StringContent(_model), "model");
            form.Add(new StringContent("FeedbackWindow upload"), "note");
            using FileStream stream = File.OpenRead(path);
            form.Add(new StreamContent(stream), "file", Path.GetFileName(path));
            using HttpResponseMessage response = await http.PostAsync("https://stats.l-mechrevo.cn/api/diagnostic.php", form);
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                StatusText.Text = WpfStrings.L("上传失败：", "Upload failed: ") + (int)response.StatusCode;
                return;
            }
            using JsonDocument doc = JsonDocument.Parse(body);
            string ticket = doc.RootElement.GetProperty("data").GetProperty("ticket").GetString() ?? "";
            StatusText.Text = WpfStrings.L("已上传，编号 ", "Uploaded, ticket ") + ticket;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.L("上传失败：", "Upload failed: ") + ex.Message;
        }
    }

    private void Issues_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/LiangyuLu-lly/L-Mechrevo/issues") { UseShellExecute = true });
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_8;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_9 + ex.Message;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
