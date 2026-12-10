namespace L_Mechrevo.WpfP0.Services;

/// <summary>
/// 截图预览版开关（编译符号 LIGHT_PREVIEW）。开启时：灯光通道全部按可用显示（灯带/LOGO/铰链），
/// 编辑器里的开关固定显示为开，但任何灯光下发都在入口短路，不碰硬件。
/// 普通构建不含该符号，行为完全不变。
/// </summary>
internal static class LightPreviewMode
{
    internal static readonly bool Enabled =
#if LIGHT_PREVIEW
        true;
#else
        false;
#endif
}
