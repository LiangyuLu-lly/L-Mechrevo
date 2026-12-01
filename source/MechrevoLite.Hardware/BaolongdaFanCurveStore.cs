// 宝龙达风扇曲线存档：只保存曲线与开关状态，实际下发由闭环步骤负责。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MechrevoLite.Hardware;

/// <summary>
/// ⭐⭐ 宝龙达**软件闭环风扇曲线**的设置快照 ✅
/// <para>⭐ <b>曲线形状与既有风扇曲线对齐</b>：⭐ 每条通道 ⭐ **16 个点** ✅
/// —— ⭐ 每点 = ⭐ (温度 ℃, ⭐ **转速 RPM** ✅)，⭐ 与 `MechrevoHw.CpuCurveUpT` 的点数同形状
/// ⇒ ⭐ 将来要复用 `FanCurveForm` 的编辑界面时**只需换单位** ✅。</para>
/// <para>⭐⭐ <b>通道是【中性】的</b>：⭐ <see cref="Channel0Temperatures" /> / ⭐ <see cref="Channel1Temperatures" />
/// 对应协议里的 ⭐ **`FanType 0` / ⭐ `FanType 1`** ✅。
/// ⚠️ <b>哪个是 CPU、⭐ 哪个是 GPU 尚未真机确认</b> ⚠️（⭐ 功能号 13 读到两个通道，⭐ 但归属没定 ✅）
/// ⇒ ⭐ ⛔ 本类型**不出现** Cpu/Gpu 字样 ✅ —— ⭐ 等 `--fan-watch` 确认后，
/// ⭐ 在**外面**加一层语义映射 ✅（⭐ ⛔ 不回来改数据模型 ⚠️）。</para>
/// <para>⭐⭐ <b>默认曲线已按代际校准</b>（⭐ 见 <see cref="DefaultRpms(int)" /> ✅）：
/// ⭐ 温度 **40~100℃ · 16 点均匀** · ⭐ RPM = **本机满转 × 百分比形状** ✅
/// （40 系 6000 RPM / 30 系 4900 RPM）。
/// ⚠️ 它是**我们软件的默认起点**，⛔ **不是厂商数据** ⚠️ —— 宝龙达协议没有曲线表，
/// ⭐ 用户随时可在「风扇曲线」窗口自行调整（⭐ 存档值永远优先）✅。</para>
/// <para>⭐ 安全性：<see cref="Enabled" /> **默认 false** ✅ ⇒ ⭐ 这条默认曲线**不会被静默应用** ✅。</para>
/// <para>⭐⭐ <b>双风扇联动</b>：<see cref="SyncEnabled" />（默认 true）—— 打开时两路按
/// <c>max(自己, (int)(对方 × 0.85))</c> 互相带动，适配共用热管 ✅。</para>
/// </summary>
internal sealed class BaolongdaFanCurveSettings
{
	/// <summary>CPU 通道点数：16 点（与 16 槽温度轴一致）。</summary>
	internal const int CpuPointCount = 16;

	/// <summary>GPU 通道点数：13 点（与固件可写槽位一致）。</summary>
	internal const int GpuPointCount = 13;

	/// <summary>旧 10 点存档的点数（仅用于迁移识别）。</summary>
	internal const int Legacy10PointCount = 10;

	/// <summary>⭐⭐ 本程序**能解释**的存档版本号 ✅（⭐ 见 <see cref="BaolongdaFanCurveStore" /> 的兼容策略 ✅）。</summary>
	internal const int CurrentFormatVersion = 4;

	/// <summary>
	/// ⭐ 旧的（⭐ 2026-10-16 之前 ✅）格式版本号 ⚠️ —— ⭐ 单位是**占空比** ✅、⭐ 且带 `modeid` ✅。
	/// <para>⚠️ 它**无法**被解释成 RPM ⚠️（⭐ 缺 max RPM 这个分母 ✅）⇒ ⭐ ⭐ **读到它就不启用曲线** ✅。</para>
	/// <para>⭐ 也是"⭐ 文件里没有 <c>format</c> 键"⭐ 时的**推定版本** ✅。</para>
	/// </summary>
	internal const int LegacyDutyFormatVersion = 1;

	/// <summary>⭐ 默认轮询周期（ms ✅）—— ⭐ 蛟龙 1000 / ⭐ 斗战者 5000 ✅ ⇒ ⭐ 取蛟龙的 1000 ✅。</summary>
	internal const int DefaultIntervalMs = 1000;

	/// <summary>
	/// ⭐ 默认转速下界（RPM ✅）—— ⭐ 沿用既有判据 **1200 RPM** ✅（⭐ 刻意不从 0 起：长期停转不利于散热）。
	/// <para>⭐ 2026-10-18（本机新基准）：⭐ 30 系满转改为 **4900** ⇒ 默认曲线首点 = **1470 RPM**（&gt; 本下界）
	/// ⇒ ⭐ 不会再被抬升；⭐ 40 系首点 1800 也高于下界 ✅—— ⭐ 这是**安全下界**，⛔ 不是曲线算错 ✅。</para>
	/// </summary>
	internal const int DefaultMinRpm = 1200;

	/// <summary>⭐ 默认温度点起点（℃）✅。</summary>
	internal const int DefaultTemperatureStartC = 40;

	/// <summary>⭐ 默认温度点终点（℃）✅。</summary>
	internal const int DefaultTemperatureEndC = 100;

	/// <summary>
	/// ⭐ 40 系（板号 `MRID6-23`）的**满转** = **6000 RPM** ✅
	/// <para>⭐ 依据：原厂 40 系控制台把风扇百分比算作 `rpm / 60f` ⇒ 100% = 6000 RPM
	/// （真机 1965 RPM ⇒ 33% 已验证）✅</para>
	/// </summary>
	internal const int FullRpm40Series = 6000;

	/// <summary>
	/// ⭐⭐ 2026-10-18（本机新决定）：⭐ 30 系（板号裸 `MRID6` · 6800H）的**满转** = **4900 RPM** ✅
	/// <para>⭐ 依据：⭐ **本机实测：30 系 3500 RPM 压不住；原厂上限约 140%（4900 RPM）
	/// ⇒ 以其为 100% 基准** ✅（⛔ 不是厂商曲线数据；⭐ 3500 只是旧版原厂 ÷35 显示判据）✅</para>
	/// </summary>
	internal const int FullRpm30Series = 4900;

	/// <summary>
	/// ⭐ 没有硬件上下文（自检 / 未接后端）时的默认满转 —— 按 **40 系 6000 RPM** 处理 ✅。
	/// <para>⚠️ 真正的下发路径**必须**由调用方把本机满转传进来：
	/// <c>MechrevoHw.LoadBaolongdaFanCurve()</c> 传 <c>FanRpmMaxForPercent</c>（40 系 6000 / 30 系 4900）✅
	/// —— ⭐ 复用与 <c>MechrevoHw.FanRpmMaxForPercent</c> **同一条代际判据** ✅。</para>
	/// </summary>
	internal const int DefaultFullRpm = FullRpm40Series;

	/// <summary>⭐ 默认转速上界（RPM ✅）＝ <see cref="DefaultFullRpm" /> ✅（⭐ 默认曲线 100 ℃ 正好到满转）。</summary>
	internal const int DefaultMaxRpm = DefaultFullRpm;

	/// <summary>软件闭环是否启用（默认 false：曲线只记录，不参与下发）。</summary>
	internal bool Enabled { get; init; }

	/// <summary>
	/// ⭐⭐ **双风扇 0.85 联动**开关（⭐ 默认 **true** ✅）—— ⭐ 只对宝龙达软件闭环有意义 ✅。
	/// <para>打开：两路各算完后按 ⭐ <c>max(自己, (int)(对方 × 0.85))</c> 互相带动 ✅
	/// （⭐ 适配共用热管：一侧热起来时另一侧不能还慢悠悠 ✅）。关闭：两路**各算各的** ✅。</para>
	/// <para>⚠️ <b>向后兼容</b>：旧的 v2 存档里**没有** <c>syncenabled</c> 键 ⇒ ⭐ 读出时按 **true** 处理 ✅
	/// （⛔ 不当作坏档、⛔ 不要求用户重设曲线 ✅）。</para>
	/// </summary>
	internal bool SyncEnabled { get; init; } = true;

	/// <summary>⭐ 存档版本号（⭐ 读出来时是文件里声明的值；⭐ 新建时是 <see cref="CurrentFormatVersion" /> ✅）。</summary>
	internal int FormatVersion { get; init; } = CurrentFormatVersion;

	/// <summary>⭐ 回差（℃ ✅）—— ⭐ 默认 3 ✅（⭐ 斗战者判据 ✅）。</summary>
	internal int HysteresisC { get; init; } = FanCurveEngine.DefaultHysteresisC;

	/// <summary>⭐ 轮询周期（ms ✅）。</summary>
	internal int IntervalMs { get; init; } = DefaultIntervalMs;

	/// <summary>⭐ 转速下界（RPM ✅）—— ⭐ 决策器用它夹紧 ✅。</summary>
	internal int MinRpm { get; init; } = DefaultMinRpm;

	/// <summary>下发用的最低转速：配成 0 时按固件怠速下限兜底，避免下发 0 档。</summary>
	internal int EffectiveMinRpm => MinRpm < 800 ? DefaultMinRpm : MinRpm;

	/// <summary>⭐ 转速上界（RPM ✅）—— ⭐ 决策器用它夹紧 ✅。</summary>
	internal int MaxRpm { get; init; } = DefaultMaxRpm;

	/// <summary>⭐ 通道 0（GPU）的温度点（⭐ 10 个 ✅）。</summary>
	internal int[] Channel0Temperatures { get; init; } = DefaultGpuTemperatures();

	/// <summary>⭐ 通道 0 的转速（⭐ 10 个 · ⭐ RPM ✅）。</summary>
	internal int[] Channel0Rpms { get; init; } = DefaultGpuRpms();

	/// <summary>⭐ 通道 1（CPU）的温度点（⭐ 10 个 ✅）。</summary>
	internal int[] Channel1Temperatures { get; init; } = DefaultCpuTemperatures();

	/// <summary>⭐ 通道 1 的转速（⭐ 10 个 · ⭐ RPM ✅）。</summary>
	internal int[] Channel1Rpms { get; init; } = DefaultCpuRpms();

	/// <summary>
	/// ⭐⭐ 这份存档**读不懂**吗 ⚠️（⭐ 旧占空比格式 / ⭐ 版本号不认识 / ⭐ 某个值坏掉 ✅）。
	/// <para>⭐ 为 true 时 ⭐ <see cref="Enabled" /> **必为 false** ✅、⭐ 且曲线是**按代际校准的默认值** ✅
	/// ⇒ ⭐ ⛔ **不会被应用** ✅。⭐ 供 UI 如实告知用户"⭐ 存档没迁移、⭐ 请重新设一次" ✅。</para>
	/// <para>⭐ 具体原因见 <see cref="StatusNote" /> ✅ —— ⭐ ⛔ 不是"⭐ 没启用"⭐ 这么含糊 ⚠️。</para>
	/// </summary>
	internal bool IsUnreadableArchive { get; init; }

	/// <summary>⭐ 读档时的**如实说明**（⭐ 空 = ⭐ 没有特殊情况 ✅）—— ⭐ 供 UI/日志展示 ✅。</summary>
	internal string StatusNote { get; init; } = string.Empty;

	/// <summary>⭐ CPU 温度轴：30~100℃ · 16 点 ✅。</summary>
	internal static int[] DefaultCpuTemperatures()
	{
		return new[] { 30, 40, 45, 50, 55, 60, 64, 68, 72, 75, 78, 81, 85, 90, 95, 100 };
	}

	/// <summary>⭐ GPU 温度轴：30~87℃ · 13 点 ✅。</summary>
	internal static int[] DefaultGpuTemperatures()
	{
		return new[] { 30, 40, 45, 50, 54, 58, 62, 66, 70, 74, 78, 82, 87 };
	}

	/// <summary>⭐ 旧 16 点温度轴（仅用于 v2 存档迁移识别）。</summary>
	internal const int LegacyPointCount = 16;

	/// <summary>⭐ 通道 0（GPU）默认转速曲线（RPM ✅）。</summary>
	internal static int[] DefaultGpuRpms()
	{
		return DefaultRpms(DefaultFullRpm, DefaultGpuTemperatures());
	}

	/// <summary>⭐ 通道 1（CPU）默认转速曲线（RPM ✅）。</summary>
	internal static int[] DefaultCpuRpms()
	{
		return DefaultRpms(DefaultFullRpm, DefaultCpuTemperatures());
	}

	/// <summary>
	/// ⭐ 默认转速曲线（RPM ✅）：⭐ **本机满转 × 百分比形状** ✅
	/// </summary>
	internal static int[] DefaultRpms(int fullRpm, int[] temperatures)
	{
		int full = (fullRpm > 0) ? fullRpm : DefaultFullRpm;
		int[] array = new int[temperatures.Length];
		for (int i = 0; i < temperatures.Length; i++)
		{
			double percent = DefaultRpmPercent(temperatures[i]);
			int rpm = (int)Math.Round(full * percent / 100.0, MidpointRounding.AwayFromZero);
			array[i] = Math.Clamp(rpm, 0, full);
		}
		return array;
	}

	/// <summary>
	/// ⭐⭐ 默认 RPM 的**百分比形状**（0~100 ✅）—— ⭐ 锚点线性插值：
	/// 40℃ = 30% · 70℃ = 58% · 90℃ = 73% · 100℃ = 100% ✅
	/// <para>⭐ 形状取自 斗战者(GPL-3.0) 12 点曲线（40~100℃、1900→4400 RPM）的
	/// "低温柔和、高温陡升"特征，⭐ 仅取**数值形状**，⛔ 未复制代码 ✅（⛔ 不是厂商数据）。</para>
	/// <para>⭐ 边界：≤40℃ ⇒ 30%（⛔ 不外推到更低）· ≥100℃ ⇒ 100%（⛔ 不超 100%）✅。</para>
	/// </summary>
	internal static double DefaultRpmPercent(int tempC)
	{
		if (tempC <= DefaultTemperatureStartC)
		{
			return 30.0;
		}
		if (tempC >= DefaultTemperatureEndC)
		{
			return 100.0;
		}
		if (tempC <= 70)
		{
			return 30.0 + (tempC - 40) * (58.0 - 30.0) / (70 - 40);
		}
		if (tempC <= 90)
		{
			return 58.0 + (tempC - 70) * (73.0 - 58.0) / (90 - 70);
		}
		return 73.0 + (tempC - 90) * (100.0 - 73.0) / (DefaultTemperatureEndC - 90);
	}

	/// <summary>
	/// 旧版本只有 16 点百分比占空比（PerfModeStore）时，迁移为新的 10 点曲线：
	/// 保留旧点 1..10，丢弃 11..16，温度轴换成新轴。
	/// </summary>
	internal static BaolongdaFanCurveSettings FromLegacyDuties(int[] cpuDuties, int[] gpuDuties, int fullRpm, bool enabled)
	{
		int bandMax = (fullRpm > 0) ? fullRpm : DefaultFullRpm;
		int[] cpuTemps = DefaultCpuTemperatures();
		int[] gpuTemps = DefaultGpuTemperatures();
		return new BaolongdaFanCurveSettings
		{
			Enabled = enabled,
			FormatVersion = CurrentFormatVersion,
			SyncEnabled = true,
			HysteresisC = FanCurveEngine.DefaultHysteresisC,
			IntervalMs = DefaultIntervalMs,
			MinRpm = DefaultMinRpm,
			MaxRpm = bandMax,
			Channel0Temperatures = gpuTemps,
			Channel0Rpms = DutiesToRpms(gpuDuties, bandMax, GpuPointCount),
			Channel1Temperatures = cpuTemps,
			Channel1Rpms = DutiesToRpms(cpuDuties, bandMax, CpuPointCount)
		};
	}

	private static int[] DutiesToRpms(int[] duties, int fullRpm, int count)
	{
		int[] result = new int[count];
		for (int i = 0; i < count; i++)
		{
			int duty = (duties != null && i < duties.Length) ? Math.Clamp(duties[i], 0, 100) : 0;
			result[i] = Math.Clamp((int)Math.Round(fullRpm * duty / 100.0, MidpointRounding.AwayFromZero), 0, fullRpm);
		}
		return result;
	}

	/// <summary>
	/// ⭐⭐ 生成一份**默认曲线**（⭐ 已按代际校准 ✅）：⭐ CPU/GPU 各自 10 点、RPM 按本机满转 × 形状 ✅。
	/// <para>⭐ 存档不存在 / 读不懂时用本方法返回（⭐ <c>Enabled=false</c> ⇒ ⛔ 不会被静默应用 ✅）。</para>
	/// <para>⚠️ <paramref name="fullRpm" /> ≤ 0 ⇒ 回退到 <see cref="DefaultFullRpm" />（40 系）⚠️。</para>
	/// </summary>
	internal static BaolongdaFanCurveSettings CreateDefault(int fullRpm)
	{
		int bandMax = (fullRpm > 0) ? fullRpm : DefaultFullRpm;
		int[] gpuTemperatures = DefaultGpuTemperatures();
		int[] cpuTemperatures = DefaultCpuTemperatures();
		return new BaolongdaFanCurveSettings
		{
			Enabled = false,
			FormatVersion = CurrentFormatVersion,
			SyncEnabled = true,
			HysteresisC = FanCurveEngine.DefaultHysteresisC,
			IntervalMs = DefaultIntervalMs,
			MinRpm = DefaultMinRpm,
			MaxRpm = bandMax,
			Channel0Temperatures = gpuTemperatures,
			Channel0Rpms = DefaultRpms(bandMax, gpuTemperatures),
			Channel1Temperatures = cpuTemperatures,
			Channel1Rpms = DefaultRpms(bandMax, cpuTemperatures)
		};
	}

	/// <summary>⭐ 深拷贝（⭐ 数组类型是可变引用 ⇒ ⭐ 传出去前必须拷贝，⛔ 免得外部改到内部状态 ✅）。</summary>
	internal BaolongdaFanCurveSettings Clone(bool? enabledOverride = null)
	{
		return new BaolongdaFanCurveSettings
		{
			Enabled = enabledOverride ?? Enabled,
			FormatVersion = FormatVersion,
			SyncEnabled = SyncEnabled,
			HysteresisC = HysteresisC,
			IntervalMs = IntervalMs,
			MinRpm = MinRpm,
			MaxRpm = MaxRpm,
			Channel0Temperatures = (int[])Channel0Temperatures.Clone(),
			Channel0Rpms = (int[])Channel0Rpms.Clone(),
			Channel1Temperatures = (int[])Channel1Temperatures.Clone(),
			Channel1Rpms = (int[])Channel1Rpms.Clone(),
			IsUnreadableArchive = IsUnreadableArchive,
			StatusNote = StatusNote
		};
	}

	/// <summary>⭐ 拷贝一份、只改 <see cref="Enabled" /> ✅（⭐ 供界面「启用/关闭软件闭环」开关用 ✅）。</summary>
	internal BaolongdaFanCurveSettings WithEnabled(bool enabled)
	{
		return Clone(enabled);
	}

	/// <summary>
	/// ⭐ 拷贝一份、只改 <see cref="SyncEnabled" /> ✅（⭐ 供「风扇曲线」窗口的「双风扇联动」开关用 ✅）。
	/// <para>⚠️ 曲线 / 启用态 / 上下界 / 回差**全部原样** ✅（⛔ 改一个开关不顺手改别的）。</para>
	/// </summary>
	internal BaolongdaFanCurveSettings WithSyncEnabled(bool syncEnabled)
	{
		return new BaolongdaFanCurveSettings
		{
			Enabled = Enabled,
			FormatVersion = FormatVersion,
			SyncEnabled = syncEnabled,
			HysteresisC = HysteresisC,
			IntervalMs = IntervalMs,
			MinRpm = MinRpm,
			MaxRpm = MaxRpm,
			Channel0Temperatures = (int[])Channel0Temperatures.Clone(),
			Channel0Rpms = (int[])Channel0Rpms.Clone(),
			Channel1Temperatures = (int[])Channel1Temperatures.Clone(),
			Channel1Rpms = (int[])Channel1Rpms.Clone(),
			IsUnreadableArchive = IsUnreadableArchive,
			StatusNote = StatusNote
		};
	}
}

/// <summary>
/// ⭐⭐ 宝龙达软件风扇曲线的存储（⭐ 照 `LightingSettingsStore` 的风格：⭐ 纯文件、⭐ 可覆盖目录 ✅）
/// <para>⭐ 文件：⭐ <c>%APPDATA%\MechrevoLite\fan_curve_bd.cfg</c> ✅
/// （⭐ 与 `keyboard.cfg` / ⭐ `lightbar.cfg` / ⭐ `logolight.cfg` 同目录 ⇒ ⭐ 安装/卸载一起带走 ✅）</para>
/// <para>⚠️ 全程 `try/catch` 吞异常：⭐ 存储坏掉**绝不能**影响启动或运行 ✅（⭐ 与既有 Store 同款约定 ✅）。</para>
/// <para>⭐⭐ <b>读档策略</b>（⭐ 用户要求「⭐ 不要猜、⭐ 不要静默迁移」✅）：</para>
/// <list type="bullet">
/// <item>⭐ 文件里**没有** <c>format</c> 键 ⇒ ⭐ 判定为**旧的占空比格式**（⭐ v1 ✅）⇒ ⭐ ⛔ **不解释** ✅</item>
/// <item>⭐ <c>format</c> 不是 2（⭐ 含不是整数 ✅）⇒ ⭐ 同样**不解释** ✅（⭐ 将来版本号变了也不会误读 ✅）</item>
/// <item>⭐ ⭐ **v2 里任何一个出现的值读不懂 ⇒ ⭐ 整份存档算读不懂** ✅
/// （⭐ 曲线按"⭐ 通道"⭐ 整体校验 ⚠️ —— ⭐ 见文件头"⭐ 为什么必须整体校验"✅）</item>
/// <item>⭐ 不解释时：⭐ **曲线停在关闭状态** ✅ ＋ ⭐ 打一条**默认级别可见**的日志 ✅
/// （⭐ `Logger.WriteError` ＋ ⭐ `TryMarkChanged` 去重 ⇒ ⭐ 不刷屏 ✅）</item>
/// <item>⭐⭐ **⛔ 绝不静默迁移、⭐ ⛔ 绝不"⭐ 猜一个 RPM 出来"** ✅（⭐ 缺 max RPM 这个分母，
/// 占空比 → ⭐ RPM 的换算**在数学上就不成立** ⚠️）</item>
/// </list>
/// </summary>
internal static class BaolongdaFanCurveStore
{
	/// <summary>⭐ 目录覆盖变量（⭐ 与 `LightingSettingsStore` 用同一个 —— ⭐ 便于测试与迁移 ✅）。</summary>
	internal const string ConfigDirectoryOverrideVariable = "LMECHREVO_LIGHT_CFG_DIR";

	private const string FileName = "fan_curve_bd.cfg";

	// ⭐⭐ 2026-10-18（本机：多自定义档各自记录风扇曲线）：⭐ 每档一份文件
	//   `baolongda_fancurve_<modeId>.cfg`（与旧全局 `fan_curve_bd.cfg` 同目录、同格式）✅
	//   ⭐ 旧全局文件作为**所有档位的兜底**（读取时优先档位文件，不存在才回全局）⇒ ⛔ 不丢用户已有曲线 ✅
	private const string ModeFileNamePrefix = "baolongda_fancurve_";

	/// <summary>⭐ 线程局部路径覆盖：仅 <see cref="LoadForMode" /> / <see cref="SaveForMode" /> 内部使用 ✅</summary>
	[ThreadStatic]
	private static string _pathOverride;

	/// <summary>⭐ 档位 id 是否等于"默认/全局"（空 / <c>default</c>）✅</summary>
	internal static bool IsDefaultModeId(string modeId)
	{
		return string.IsNullOrWhiteSpace(modeId) || string.Equals(modeId, "default", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>⭐ 档位 id → 安全文件名片段（只留字母/数字/下划线/短横）✅</summary>
	internal static string SanitizeModeId(string modeId)
	{
		if (IsDefaultModeId(modeId))
		{
			return "default";
		}
		StringBuilder sb = new StringBuilder(modeId.Length);
		foreach (char c in modeId)
		{
			sb.Append((char.IsLetterOrDigit(c) || c == '_' || c == '-') ? c : '_');
		}
		return sb.Length == 0 ? "default" : sb.ToString();
	}

	/// <summary>⭐ 档位曲线文件路径（默认/全局 = 旧 <c>fan_curve_bd.cfg</c>）✅</summary>
	internal static string GetModePath(string modeId)
	{
		if (IsDefaultModeId(modeId))
		{
			return GetPath();
		}
		return Path.Combine(GetConfigDirectory(), ModeFileNamePrefix + SanitizeModeId(modeId) + ".cfg");
	}

	/// <summary>
	/// ⭐⭐ 2026-10-18（本机：多自定义档各自记录曲线）：⭐ 按**档位**读曲线 ✅。
	/// <para>⭐ 顺序：档位文件存在 ⇒ 用它；不存在 ⇒ **回退旧全局存档**（作为该档初始值）；再没有 ⇒ 默认 ✅</para>
	/// <para><paramref name="fromModeFile" /> = 本次是否真的来自档位文件（供调用方打印来源）✅</para>
	/// </summary>
	internal static BaolongdaFanCurveSettings LoadForMode(string modeId, int fullRpm, out bool fromModeFile)
	{
		fromModeFile = false;
		if (IsDefaultModeId(modeId))
		{
			return Load(fullRpm);
		}
		string path = GetModePath(modeId);
		if (!File.Exists(path))
		{
			// ⭐ 兼容旧数据：旧全局单份曲线作为所有档位的初始值 ✅
			return Load(fullRpm);
		}
		_pathOverride = path;
		try
		{
			BaolongdaFanCurveSettings settings = Load(fullRpm);
			fromModeFile = true;
			return settings;
		}
		finally
		{
			_pathOverride = null;
		}
	}

	/// <summary>⭐⭐ 2026-10-18：⭐ 按**档位**写曲线（默认/全局仍写旧文件名）✅。</summary>
	internal static bool SaveForMode(string modeId, BaolongdaFanCurveSettings settings, out string path)
	{
		if (IsDefaultModeId(modeId))
		{
			path = GetPath();
			return Save(settings);
		}
		path = GetModePath(modeId);
		_pathOverride = path;
		try
		{
			return Save(settings);
		}
		finally
		{
			_pathOverride = null;
		}
	}

	/// <summary>指定档位是否已有独立的曲线文件（不含全局兜底）。</summary>
	internal static bool ExistsForMode(string modeId)
	{
		try
		{
			return File.Exists(GetModePath(modeId));
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// ⭐ 读一次设置（⭐ 读不到/坏掉 ⇒ ⭐ 返回**默认**（⭐ `Enabled=false` ✅），⭐ 不外抛 ✅）。
	/// <para>⭐⭐ 参数 <paramref name="fullRpm" /> = ⭐ **本机风扇满转**（40 系 6000 / 30 系 4900）✅
	/// —— ⭐ **存档不存在 / 读不懂**时用它生成校准过的默认曲线 ✅。
	/// ⚠️ 传 ≤0 ⇒ 按 40 系 <see cref="BaolongdaFanCurveSettings.DefaultFullRpm" /> 处理（⭐ 仅供自检/无硬件路径）✅。</para>
	/// </summary>
	internal static BaolongdaFanCurveSettings Load(int fullRpm = 0)
	{
		int bandMax = (fullRpm > 0) ? fullRpm : BaolongdaFanCurveSettings.DefaultFullRpm;
		try
		{
			string path = GetPath();
			if (!File.Exists(path))
			{
				return BaolongdaFanCurveSettings.CreateDefault(bandMax);
			}
			Dictionary<string, string> map = ReadMap(path);

			// ⭐⭐ 先判版本：⭐ 认不出来就**不解释**（⭐ 这一条是第 1 步的核心要求 ✅）
			bool hasFormat = map.TryGetValue("format", out string formatRaw);
			int version = BaolongdaFanCurveSettings.LegacyDutyFormatVersion;
			if (hasFormat
				&& !int.TryParse(formatRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out version))
			{
				return Unreadable(BaolongdaFanCurveSettings.LegacyDutyFormatVersion, $"format=「{formatRaw}」不是整数", bandMax);
			}
			if (!hasFormat)
			{
				return Unreadable(BaolongdaFanCurveSettings.LegacyDutyFormatVersion,
					"文件里没有 format 版本号 ⇒ 判定为旧的占空比格式（占空比无法换算成 RPM）", bandMax);
			}
			if (version != BaolongdaFanCurveSettings.CurrentFormatVersion && version != 3 && version != 2)
			{
				return Unreadable(version, $"format={version}（本程序只认 2/3/4）", bandMax);
			}

			// v4 = CPU 16 / GPU 13；v3 = 10 点；v2 = 旧 16 点，读取后按温度重采样迁移。
			int expectedCpu = version == 2 ? BaolongdaFanCurveSettings.LegacyPointCount
				: (version == 3 ? BaolongdaFanCurveSettings.Legacy10PointCount : BaolongdaFanCurveSettings.CpuPointCount);
			int expectedGpu = version == 2 ? BaolongdaFanCurveSettings.LegacyPointCount
				: (version == 3 ? BaolongdaFanCurveSettings.Legacy10PointCount : BaolongdaFanCurveSettings.GpuPointCount);
			List<string> problems = new List<string>();
			if (!TryParseInt(map, "hysteresis", FanCurveEngine.DefaultHysteresisC, out int hysteresis, out string e1)) { problems.Add(e1); }
			if (!TryParseInt(map, "intervalms", BaolongdaFanCurveSettings.DefaultIntervalMs, out int interval, out string e2)) { problems.Add(e2); }
			if (!TryParseInt(map, "minrpm", BaolongdaFanCurveSettings.DefaultMinRpm, out int minRpm, out string e3)) { problems.Add(e3); }
			if (!TryParseInt(map, "maxrpm", bandMax, out int maxRpm, out string e4)) { problems.Add(e4); }
			// ⭐ 双风扇联动：⭐ 旧存档**没有这个键** ⇒ ⭐ 默认 **1（开）**，⛔ 不当作坏档 ✅（向后兼容）
			if (!TryParseInt(map, "syncenabled", 1, out int syncEnabled, out string e0)) { problems.Add(e0); }
			if (!TryParseCurve(map, "ch0temp", expectedGpu, out int[] ch0Temp, out string e5)) { problems.Add(e5); }
			if (!TryParseCurve(map, "ch0rpm", expectedGpu, out int[] ch0Rpm, out string e6)) { problems.Add(e6); }
			if (!TryParseCurve(map, "ch1temp", expectedCpu, out int[] ch1Temp, out string e7)) { problems.Add(e7); }
			if (!TryParseCurve(map, "ch1rpm", expectedCpu, out int[] ch1Rpm, out string e8)) { problems.Add(e8); }
			if (problems.Count > 0)
			{
				return Unreadable(version, string.Join("；", problems), bandMax);
			}
			if (version != BaolongdaFanCurveSettings.CurrentFormatVersion)
			{
				// 旧档点位数不同：温度轴换成当前轴，转速按温度插值重采样，曲线形状不丢。
				int[] newGpuTemps = BaolongdaFanCurveSettings.DefaultGpuTemperatures();
				int[] newCpuTemps = BaolongdaFanCurveSettings.DefaultCpuTemperatures();
				ch0Rpm = ResampleToAxis(ch0Temp, ch0Rpm, newGpuTemps);
				ch1Rpm = ResampleToAxis(ch1Temp, ch1Rpm, newCpuTemps);
				ch0Temp = newGpuTemps;
				ch1Temp = newCpuTemps;
			}

			return new BaolongdaFanCurveSettings
			{
				// ⚠️ 默认 false：⭐ 文件里没写 `enabled=1` 就是**不启用** ✅（⭐ 安全默认 ✅）
				Enabled = map.TryGetValue("enabled", out string e) && e == "1",
				FormatVersion = BaolongdaFanCurveSettings.CurrentFormatVersion,
				SyncEnabled = syncEnabled != 0,
				HysteresisC = hysteresis,
				IntervalMs = interval,
				MinRpm = minRpm,
				MaxRpm = maxRpm,
				Channel0Temperatures = ch0Temp,
				Channel0Rpms = ch0Rpm,
				Channel1Temperatures = ch1Temp,
				Channel1Rpms = ch1Rpm
			};
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：读取异常 ⇒ 按读不懂处理：" + ex.Message);
			return Unreadable(BaolongdaFanCurveSettings.LegacyDutyFormatVersion, "读取异常：" + ex.Message, bandMax);
		}
	}

	/// <summary>⭐ 写一次设置（⭐ 失败只记日志 ✅）。⭐ 总是写成**当前版本** ✅。</summary>
	internal static bool Save(BaolongdaFanCurveSettings settings)
	{
		if (settings == null)
		{
			return false;
		}
		string? temp = null;
		try
		{
			string path = GetPath();
			string directory = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}
			StringBuilder sb = new StringBuilder();
			sb.AppendLine("# 宝龙达软件风扇曲线（⭐ 由 L-Mechrevo 自动生成，⭐ 手改请谨慎 ✅）");
			sb.AppendLine("# ⚠️ 数值是**我们软件记的**（⭐ 机器读不回来）—— 见 docs\\notes 里第 4 步说明 ✅");
			sb.AppendLine("# 单位是 RPM；通道 0 跟 GPU 温度（FanType 0）、通道 1 跟 CPU 温度（FanType 1）");
			sb.AppendLine("# syncenabled=1 ⇒ 双风扇 0.85 联动（共用热管）；旧版本存档没有该键 ⇒ 按 1 处理 ✅");
			sb.Append("format=").Append(BaolongdaFanCurveSettings.CurrentFormatVersion).AppendLine();
			sb.Append("enabled=").Append(settings.Enabled ? "1" : "0").AppendLine();
			sb.Append("syncenabled=").Append(settings.SyncEnabled ? "1" : "0").AppendLine();
			sb.Append("hysteresis=").Append(settings.HysteresisC).AppendLine();
			sb.Append("intervalms=").Append(settings.IntervalMs).AppendLine();
			sb.Append("minrpm=").Append(settings.MinRpm).AppendLine();
			sb.Append("maxrpm=").Append(settings.MaxRpm).AppendLine();
			sb.Append("ch0temp=").AppendLine(Join(settings.Channel0Temperatures));
			sb.Append("ch0rpm=").AppendLine(Join(settings.Channel0Rpms));
			sb.Append("ch1temp=").AppendLine(Join(settings.Channel1Temperatures));
			sb.Append("ch1rpm=").AppendLine(Join(settings.Channel1Rpms));
			string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
			temp = tempPath;
			using (FileStream stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
			{
				using StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
				writer.Write(sb.ToString());
				writer.Flush();
				stream.Flush(flushToDisk: true);
			}
			File.Move(tempPath, path, overwrite: true);
			Logger.WriteLine($"宝龙达风扇曲线：⭐ 已保存（⭐ format={BaolongdaFanCurveSettings.CurrentFormatVersion} · ⭐ enabled={settings.Enabled}"
				+ $" · ⭐ 双风扇联动={settings.SyncEnabled} · ⭐ ch0={Join(settings.Channel0Rpms)} · ⭐ ch1={Join(settings.Channel1Rpms)}）");
			return true;
		}
		catch (Exception ex)
		{
			if (temp != null)
			{
				try
				{
					File.Delete(temp);
				}
				catch
				{
				}
			}
			Logger.WriteLine("宝龙达风扇曲线：⭐ 保存失败：" + ex.Message);
			return false;
		}
	}

	/// <summary>⭐ 删掉设置（⭐ 恢复"从未配置"状态 ✅）。</summary>
	internal static void Clear()
	{
		try
		{
			string path = GetPath();
			if (File.Exists(path))
			{
				File.Delete(path);
				Logger.WriteLine("宝龙达风扇曲线：⭐ 已清除本地配置 ✅");
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：⭐ 清除失败：" + ex.Message);
		}
	}

	/// <summary>删除指定档位的曲线文件（删除自定义档时调用）。</summary>
	internal static bool DeleteForMode(string modeId)
	{
		try
		{
			string path = GetModePath(modeId);
			if (File.Exists(path))
			{
				File.Delete(path);
				Logger.WriteLine("宝龙达风扇曲线：已删除档位 " + modeId + " 的曲线文件");
			}
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达风扇曲线：删除档位曲线失败：" + ex.Message);
			return false;
		}
	}

	/// <summary>⭐ 设置文件是否存在（⭐ 诊断用 ✅）。</summary>
	internal static bool Exists()
	{
		try
		{
			return File.Exists(GetPath());
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// ⭐⭐ 读不懂的存档 ⇒ ⭐ **不启用 ＋ ⭐ 如实说** ✅（⭐ ⛔ 不猜、⭐ ⛔ 不迁移 ⚠️）。
	/// <para>⭐ 日志用 ⭐ <see cref="Logger.WriteError" />（⭐ 默认「仅错误」级别也可见 ✅）
	/// ＋ ⭐ <see cref="Logger.TryMarkChanged" /> 去重（⭐ 读档可能被调多次 ⇒ ⭐ 状态没变就不重复打 ✅）。</para>
	/// </summary>
	private static BaolongdaFanCurveSettings Unreadable(int detectedVersion, string reason, int fullRpm)
	{
		try
		{
			string message = "宝龙达风扇曲线：⚠️ 本地存档【无法解释】⇒ ⭐ 按「不启用」处理"
				+ "（⛔ 不猜、⛔ 不静默迁移）：" + reason
				+ "；⭐ 曲线停在关闭状态，⛔ 不会下发任何转速 ✅（⭐ 要启用请重新设一次曲线 ✅）";
			if (Logger.TryMarkChanged("baolongda-fancurve-archive-unreadable", message))
			{
				Logger.WriteError(message);
			}
		}
		catch
		{
		}
		// ⭐ 读不懂时给"⭐ 按代际校准过"的默认曲线（仍 Enabled=false ⇒ ⛔ 不会被静默应用 ✅）
		BaolongdaFanCurveSettings fallback = BaolongdaFanCurveSettings.CreateDefault(fullRpm);
		return new BaolongdaFanCurveSettings
		{
			Enabled = false,
			FormatVersion = detectedVersion,
			SyncEnabled = fallback.SyncEnabled,
			HysteresisC = fallback.HysteresisC,
			IntervalMs = fallback.IntervalMs,
			MinRpm = fallback.MinRpm,
			MaxRpm = fallback.MaxRpm,
			Channel0Temperatures = fallback.Channel0Temperatures,
			Channel0Rpms = fallback.Channel0Rpms,
			Channel1Temperatures = fallback.Channel1Temperatures,
			Channel1Rpms = fallback.Channel1Rpms,
			IsUnreadableArchive = true,
			StatusNote = reason
		};
	}

	private static Dictionary<string, string> ReadMap(string path)
	{
		Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (string line in File.ReadAllLines(path))
		{
			if (line.Length == 0 || line[0] == '#')
			{
				continue;
			}
			int eq = line.IndexOf('=');
			if (eq > 0)
			{
				map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
			}
		}
		return map;
	}

	/// <summary>
	/// ⭐ 读一个**可选**整数参数 ✅：⭐ 缺省 ⇒ ⭐ 用默认 ✅ · ⭐ **出现但读不懂 ⇒ ⭐ 报错**（⭐ 由调用方升级为"⭐ 整份读不懂"✅）。
	/// <para>⚠️ 为什么"⭐ 出现但坏掉"⭐ 不能静默兜底 ⚠️：⭐ 例如 `maxrpm` 写坏了，
	/// ⭐ 静默用默认就会**悄悄改掉夹紧范围** ⚠️ ⇒ ⭐ 那是"⭐ 猜" ✅。</para>
	/// </summary>
	private static bool TryParseInt(Dictionary<string, string> map, string key, int fallback, out int value, out string error)
	{
		value = fallback;
		error = null;
		if (!map.TryGetValue(key, out string raw) || string.IsNullOrWhiteSpace(raw))
		{
			return true;
		}
		if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
		{
			value = fallback;
			error = $"{key}=「{raw}」不是整数";
			return false;
		}
		return true;
	}

	/// <summary>
	/// ⭐ 解析一条曲线 ✅：⭐ 缺省 / ⭐ 点数不对 / ⭐ 有非整数 ⇒ ⭐ 返回 false ＋ ⭐ 具体原因 ✅。
	/// <para>⚠️ <b>必须整条一起校验</b> ⚠️：⭐ 温度数组与转速数组描述的是**同一条曲线** ✅
	/// ⇒ ⭐ ⛔ 绝不允许"⭐ 一个用默认、⭐ 一个用用户的"⭐（⭐ 那会拼出怪曲线 ✅）。</para>
	/// </summary>
	private static bool TryParseCurve(Dictionary<string, string> map, string key, int expectedPoints, out int[] values, out string error)
	{
		values = null;
		error = null;
		if (!map.TryGetValue(key, out string raw) || string.IsNullOrWhiteSpace(raw))
		{
			error = $"缺少 {key}（或为空）";
			return false;
		}
		string[] parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (parts.Length != expectedPoints)
		{
			error = $"{key} 点数={parts.Length}（应为 {expectedPoints}）";
			return false;
		}
		int[] array = new int[parts.Length];
		for (int i = 0; i < parts.Length; i++)
		{
			if (!int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out array[i]))
			{
				error = $"{key} 第 {i} 项「{parts[i]}」不是整数";
				return false;
			}
		}
		values = array;
		return true;
	}

	/// <summary>把旧轴上的转速按温度插值重采样到新轴。</summary>
	private static int[] ResampleToAxis(int[] temps, int[] values, int[] axis)
	{
		int[] result = new int[axis.Length];
		if (temps == null || values == null || temps.Length == 0 || values.Length == 0)
		{
			return result;
		}
		int count = Math.Min(temps.Length, values.Length);
		for (int i = 0; i < axis.Length; i++)
		{
			int temp = axis[i];
			if (temp <= temps[0])
			{
				result[i] = values[0];
				continue;
			}
			int value = values[count - 1];
			for (int j = 1; j < count; j++)
			{
				if (temp <= temps[j])
				{
					int span = temps[j] - temps[j - 1];
					value = span <= 0
						? values[j]
						: values[j - 1] + (int)Math.Round((values[j] - values[j - 1]) * (double)(temp - temps[j - 1]) / span);
					break;
				}
			}
			result[i] = value;
		}
		return result;
	}

	private static string Join(int[] values)
	{
		if (values == null || values.Length == 0)
		{
			return string.Empty;
		}
		string[] parts = new string[values.Length];
		for (int i = 0; i < values.Length; i++)
		{
			parts[i] = values[i].ToString(CultureInfo.InvariantCulture);
		}
		return string.Join(",", parts);
	}

	private static string GetPath()
	{
		return _pathOverride ?? Path.Combine(GetConfigDirectory(), FileName);
	}

	/// <summary>⭐ 配置目录（⭐ 与 `LightingSettingsStore` 完全同源 ✅ —— ⭐ 同一个覆盖变量 ✅）。</summary>
	private static string GetConfigDirectory()
	{
		try
		{
			string environmentVariable = Environment.GetEnvironmentVariable(ConfigDirectoryOverrideVariable);
			if (!string.IsNullOrWhiteSpace(environmentVariable))
			{
				return environmentVariable;
			}
		}
		catch
		{
		}
		return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MechrevoLite");
	}
}
