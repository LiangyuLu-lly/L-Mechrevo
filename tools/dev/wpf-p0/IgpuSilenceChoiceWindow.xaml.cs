using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using L_Mechrevo.WpfP0.Resources;

namespace L_Mechrevo.WpfP0;

public enum IgpuSilenceChoice
{
    Cancel,
    DisableDriver,
    KillOccupants
}

/// <summary>独显静默方式选择：只禁用驱动（不关程序）或先结束占用程序再静默。</summary>
public partial class IgpuSilenceChoiceWindow : Window
{
    public IgpuSilenceChoice Result { get; private set; } = IgpuSilenceChoice.Cancel;

    public IgpuSilenceChoiceWindow(string occupiedNames)
    {
        InitializeComponent();
        Title = WpfStrings.L("独显静默方式", "dGPU silence mode");
        MessageText.Text = WpfStrings.L(
            "独显正在被以下程序占用：\n\n" + occupiedNames +
            "\n\n请选择静默方式：\n· 禁用驱动静默：只停用独显驱动，不关闭任何程序；有程序占用时可能失败。\n· 结束占用程序静默：先结束上面这些程序，再停用独显驱动，成功率更高。",
            "The dGPU is in use by:\n\n" + occupiedNames +
            "\n\nChoose how to silence it:\n- Disable driver: stop the dGPU driver only, close nothing; may fail while apps still use it.\n- Close occupants: close the apps above first, then stop the driver; more reliable.");
        DisableDriverButton.Content = WpfStrings.L("禁用驱动静默", "Disable driver");
        KillOccupantsButton.Content = WpfStrings.L("结束占用程序静默", "Close apps first");
        CancelButton.Content = WpfStrings.L("取消", "Cancel");
        SourceInitialized += (_, _) => ApplyDarkTitleBar();
    }

    private void DisableDriver_Click(object sender, RoutedEventArgs e)
    {
        Result = IgpuSilenceChoice.DisableDriver;
        DialogResult = true;
    }

    private void KillOccupants_Click(object sender, RoutedEventArgs e)
    {
        Result = IgpuSilenceChoice.KillOccupants;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = IgpuSilenceChoice.Cancel;
        DialogResult = false;
    }

    private void ApplyDarkTitleBar()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        int enabled = 1;
        _ = DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
}
