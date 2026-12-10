using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MechrevoLite.Community;
using L_Mechrevo.WpfP0.Services;

namespace L_Mechrevo.WpfP0;

public partial class CommunityProfilesWindow : Window
{
    private readonly FanCurveWindow _ownerWindow;
    private readonly List<CommunityProfileSummary> _profiles = new();
    private CommunityFanCurve? _curve;
    private CancellationTokenSource? _loadCts;

    public CommunityProfilesWindow(FanCurveWindow ownerWindow)
    {
        InitializeComponent();
        _ownerWindow = ownerWindow;
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _loadCts?.Cancel();
    }

    private async Task RefreshAsync()
    {
        _loadCts?.Cancel();
        _curve = null;
        LoadButton.IsEnabled = false;
        CpuPreview.Load(Array.Empty<byte>(), Array.Empty<byte>());
        GpuPreview.Load(Array.Empty<byte>(), Array.Empty<byte>());
        ProfileTitle.Text = "选择左侧配置查看预览";
        ProfileMeta.Text = "";
        StatusText.Text = "正在读取社区配置…";
        try
        {
            List<CommunityProfileSummary> fetched = await CommunityProfileClient.FetchAsync(CancellationToken.None);
            string model = WpfBackend.CurrentModelName;
            _profiles.Clear();
            _profiles.AddRange(fetched
                .OrderByDescending(p => ModelMatches(p.Model, model))
                .ThenByDescending(p => p.CreatedAt, StringComparer.Ordinal)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase));
            ProfileList.ItemsSource = null;
            ProfileList.ItemsSource = _profiles;
            StatusText.Text = fetched.Count == 0
                ? "还没有审核通过的社区配置"
                : "共 " + fetched.Count + " 个配置" + (string.IsNullOrWhiteSpace(model) ? "" : " · 本机机型 " + model);
        }
        catch (Exception ex)
        {
            _profiles.Clear();
            ProfileList.ItemsSource = null;
            StatusText.Text = "读取失败：" + ex.Message;
        }
    }

    private static bool ModelMatches(string profileModel, string currentModel)
    {
        if (string.IsNullOrWhiteSpace(profileModel) || string.IsNullOrWhiteSpace(currentModel))
        {
            return false;
        }
        string left = profileModel.Trim();
        string right = currentModel.Trim();
        return left.Contains(right, StringComparison.OrdinalIgnoreCase)
            || right.Contains(left, StringComparison.OrdinalIgnoreCase);
    }

    private async void ProfileList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _loadCts?.Cancel();
        _curve = null;
        LoadButton.IsEnabled = false;
        CpuPreview.Load(Array.Empty<byte>(), Array.Empty<byte>());
        GpuPreview.Load(Array.Empty<byte>(), Array.Empty<byte>());
        if (ProfileList.SelectedItem is not CommunityProfileSummary profile)
        {
            ProfileTitle.Text = "选择左侧配置查看预览";
            ProfileMeta.Text = "";
            return;
        }

        ProfileTitle.Text = profile.Name;
        ProfileMeta.Text = (string.IsNullOrWhiteSpace(profile.Model) ? "未标注机型" : profile.Model)
            + " · 下载 " + profile.Downloads + " 次 · " + profile.Sha256.Substring(0, 12);
        StatusText.Text = "正在下载并校验…";

        CancellationTokenSource cts = new();
        _loadCts = cts;
        try
        {
            CommunityFanCurve curve = await CommunityProfileClient.DownloadAsync(profile, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(ProfileList.SelectedItem, profile))
            {
                return;
            }
            _curve = curve;
            CpuPreview.Load(curve.CpuTemps, curve.CpuDuties);
            GpuPreview.Load(curve.GpuTemps, curve.GpuDuties);
            LoadButton.IsEnabled = true;
            StatusText.Text = "校验通过 · 载入后仍需在风扇曲线窗口点“应用”";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                StatusText.Text = "下载失败：" + ex.Message;
            }
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    private void Load_Click(object sender, RoutedEventArgs e)
    {
        if (_curve == null)
        {
            return;
        }
        _ownerWindow.ImportCommunityCurve(_curve);
        DialogResult = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
