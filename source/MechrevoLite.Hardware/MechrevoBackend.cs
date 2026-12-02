// 2026-10-15（C-1 第 2 步「后端化」）：把「本机走哪个后端」从写死的「有 GCU / 没 GCU」抽成**有序候选表**。
// 用途：MechrevoHw 启动时按 MechrevoBackendOrder.Candidates 顺序**逐个探测**，第一个可用的即为 ActiveBackend。
// ⭐ 以后新增后端（例如宝龙达模具那套另行准备的 ACPI 驱动）**只需加一项**：
//     ① MechrevoBackendKind 加枚举值；② 写一个「返回非 null 即成功」的探测委托；③ 加进 Candidates 数组。
//     ⛔ MechrevoHw 里不用改任何 else/if —— 探测循环是数据驱动的（见 MechrevoHw.ConnectAsync）。
// 许可/署名：与本树同一实现，见 THIRD-PARTY-NOTICES.md 与 LICENSES\。

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace MechrevoLite.Hardware;

/// <summary>硬件后端 —— 谁在替我们读写这台机器的性能档/风扇。</summary>
internal enum MechrevoBackendKind
{
	/// <summary>还没探测过，或一个后端都没探到（此时退回 GCU 通路，行为与改动前一致）。</summary>
	None = 0,

	/// <summary>GCU 服务（MQTT 127.0.0.1:13688，走 Fan/Control 等话题）。新机型默认走这条。</summary>
	Gcu = 1,

	/// <summary>老机型 WMI 接口 <c>root\WMI:MICommonInterface</c>（内置性能档，完全不经过 GCU/MQTT）。</summary>
	LegacyMifs = 2,

	/// <summary>
	/// 宝龙达（Baolongda）模具的机械革命机型 —— ⭐ 主要目标 = **蛟龙16 的 2022 / 2023 / 2024 年款**。
	/// <para>它**不走同方的 GCU 服务**（用户 2026-10-15：「ACPI 到时候会另外准备一套给宝龙达」）。</para>
	/// <para>⭐ 2026-10-16（0.291.9 beta22.9）：本轮**开始适配**，先把骨架放好 ——
	/// 见 <see cref="BaolongdaBackend" />（⚠️ 现在只有骨架、不接真实协议；默认**探不中**，⛔ 不影响现有机型）。</para>
	/// </summary>
	Baolongda = 3,

	/// <summary>NUC / UMI（Intel 30 系）：本地 ACPI/EC + HID 控制台，不经 GCU。</summary>
	NucUmiLocal = 4,

	/// <summary>星耀：本地 WMAA（ACPI WMI）控制，不经 GCU。</summary>
	XingyaoPmc = 5,

	/// <summary>同方机型在 GCU 不可达时由本地 ACPI/EC 接管（EC 直连）。</summary>
	TongfangEc = 6,
}

/// <summary>后端探测表里的一项。探测失败一律返回 <c>null</c>（⛔ 异常由探测循环吞掉，不许让启动崩）。</summary>
internal readonly struct MechrevoBackendProbe
{
	internal MechrevoBackendProbe(MechrevoBackendKind kind, Func<object> tryCreate)
	{
		Kind = kind;
		TryCreate = tryCreate;
	}

	/// <summary>探到了就是哪一个后端。</summary>
	internal MechrevoBackendKind Kind { get; }

	/// <summary>
	/// 建后端对象：**返回非 null 即成功**（对象本身自证可用 —— 例如 <c>LegacyMifsWmi.TryCreate()</c>
	/// 内部已经做过 2 s 超时的实例枚举并试读了一次档位）；返回 null 或抛异常都算「这个后端不可用」，
	/// 由调用方继续试下一个。
	/// </summary>
	internal Func<object> TryCreate { get; }
}

/// <summary>
/// 后端**探测顺序**表 —— ⭐ 新后端唯一需要改动的地方（加一项即可）。
/// 当前只有 2 个后端：**先探老机型 MICommonInterface，探不到再落到 GCU**。
/// 次序理由：① 老接口「在不在」是**确定性**判断（WMI 类 + GUID 校验 + 2 s 超时），不会误判；
/// ② 老机型上根本没有 GCU 服务，先探 GCU 会白等一次连接超时；③ 反过来在新机型上探老接口
/// 只是一次「类不存在」的快速失败（<c>ManagementStatus.NotFound / InvalidClass</c> 被直接吞掉，连日志都不打）。
/// </summary>
internal static class MechrevoBackendOrder
{
	/// <summary>
	/// 后端探测顺序。⭐⭐ 2026-10-15 晚（用户反馈「**有 50 系本机说 GCU 连不上**」后改的）：
	/// <para>⚠️ 原顺序是「老接口 → GCU」，而 GCU 那一项用的是**无条件非 null 的哨兵**
	/// （<c>MechrevoHw.GcuBackendMarker</c>）⇒ 只要老接口探到就**永远轮不到 GCU**。而
	/// <c>root\WMI:MICommonInterface</c> 是**同方通用接口**，**新机型（含 50 系）也可能带** ⇒
	/// 那台机器会被判成老机型 ⇒ <b>根本不去连 GCU</b> ⇒ 本机看到「GCU 连不上」❌（今天 C-1 引入的新路径）。</para>
	/// <para>现改为：**「装了 GCU 服务」⇒ 优先 GCU**；没装才试老接口；两者都没有仍落到 GCU（与改动前一致，
	/// 表现为「GCU 未连接」而不是"选错后端"）。判据 <see cref="MechrevoHw.IsGcuServiceInstalled" /> 只看
	/// 服务注册表键 / GCU 是否留下过 ItemSupport 快照 —— 都是**只读**、不启服务、不发包。</para>
	/// </summary>
	internal static readonly MechrevoBackendProbe[] Candidates = new MechrevoBackendProbe[6]
	{
		// 机型规则先决定后端；GCU 检查仅存在于同方 GCU 候选中。
		new MechrevoBackendProbe(MechrevoBackendKind.Baolongda, () => BaolongdaBackend.TryCreate()),
		new MechrevoBackendProbe(MechrevoBackendKind.Gcu, () => MechrevoHw.IsGcuServiceInstalled ? MechrevoHw.GcuBackendMarker : null),
		// ⭐⭐ 2026-10-16（0.291.9 · 宝龙达适配第 3 步）：⭐ **提到老接口【之前】** ✅
		//   ⭐ 理由（⭐ 真机实测得出 ⚠️）：⭐ 宝龙达机型的 `MICommonInterface` **类 GUID 与老同方那份完全一致**
		//     （⭐ `b60bfb48-3e5b-49e4-a0e9-8cffe1b3434b` ✅）⇒ ⭐ 老接口的 GUID 校验**也会通过** ⚠️
		//     ⇒ ⭐ 若把宝龙达放在后面，⭐ 它**永远轮不到**，⭐ 新接的风扇/温度/灯效就都用不上 ✅
		//   ⚠️ 不会误伤同方（⭐ **真正的保证在 `BaolongdaBackend.TryCreate` 里那道【机型白名单】硬闸门** ✅）：
		//      ⭐ 本候选一旦探到 `MICommonInterface`，⭐ `BaolongdaBackend.TryCreate()` **会先查板号白名单**
		//      （⭐ `MRID6` 精确 / `MRID6-` 前缀 ✅）⇒ ⭐ 不在白名单 ⇒ ⭐ **立即弃掉并返回 null** ✅
		//      ⇒ ⭐ 该候选返回 null；⭐ 路由声明宝龙达时**不再换其它后端** ✅。
		//   ⚠️⚠️ 2026-10-17（30 系宝龙达整机失效修复后**必须同步更正本段**）：
		//      旧说法「`BaolongdaWmi.TryCreate` 要求真读一次 **CPU 温度（功能号 22）** 才算活体」
		//      ⭐ **已不再是事实** ⚠️ —— 该判据被证明过严：**30 系宝龙达（`MRID6`·6800H+3070Ti）
		//      实测读不到功能号 22**（官方 30 系控制台也不用它）⇒ 一个可选功能读不到却让**整机退回 legacy** ❌。
		//      现在是 ⭐ **探测与能力位解耦** ✅：⭐ 板号白名单命中 ⇒ 必接管（功能号 22 只记日志）；
		//      ⭐ 板号未命中 ⇒ 多判据任一成功（功能号 22/8/11/12/13，⭐ 见 `BaolongdaWmi.ProbeLiveness` ✅）。
		//      ⇒ ⭐ 「不误伤同方」**不靠活体判据**，⭐ 靠**白名单** ✅（⭐ 这是本次更正的核心 ✅）。
		//   ⚠️ 也不能放在 GCU **之前**：⭐ `IsGcuServiceInstalled` 为真说明这台机该走 GCU（⭐ 见上面那段注释 ⚠️）。
		new MechrevoBackendProbe(MechrevoBackendKind.LegacyMifs, () => LegacyMifsWmi.TryCreate()),
		new MechrevoBackendProbe(MechrevoBackendKind.Gcu, () => MechrevoHw.GcuBackendMarker),
        new MechrevoBackendProbe(MechrevoBackendKind.XingyaoPmc, () => MechrevoHw.GcuBackendMarker),
        new MechrevoBackendProbe(MechrevoBackendKind.NucUmiLocal, () => MechrevoHw.GcuBackendMarker),
	};

	/// <summary>
	/// 纯函数自测：只检查候选表构建，不探测、不碰硬件。
	/// </summary>
	internal static string RunProbeSelfTest()
	{
		List<string> lines = new List<string>();
		CheckCandidates(lines, MechrevoBackendKind.Baolongda, MechrevoBackendKind.Baolongda, 1);
		CheckCandidates(lines, MechrevoBackendKind.LegacyMifs, MechrevoBackendKind.LegacyMifs, 1);
		CheckCandidates(lines, MechrevoBackendKind.Gcu, MechrevoBackendKind.Gcu, 2);
        CheckCandidates(lines, MechrevoBackendKind.XingyaoPmc, MechrevoBackendKind.XingyaoPmc, 1);
        CheckCandidates(lines, MechrevoBackendKind.NucUmiLocal, MechrevoBackendKind.NucUmiLocal, 1);
        CheckCandidates(lines, MechrevoBackendKind.None, MechrevoBackendKind.None, 0);
		int fail = 0;
		foreach (string line in lines)
		{
			if (line.StartsWith("FAIL", StringComparison.Ordinal))
			{
				fail++;
			}
		}
		return "[候选表自测] PASS=" + (lines.Count - fail) + " FAIL=" + fail
			+ Environment.NewLine + string.Join(Environment.NewLine, lines);
	}

	private static void CheckCandidates(List<string> lines, MechrevoBackendKind preferred,
		MechrevoBackendKind expectedKind, int expectedCount)
	{
		MechrevoBackendProbe[] probes = CandidatesFor(preferred);
		bool ok = probes.Length == expectedCount;
		for (int i = 0; ok && i < probes.Length; i++)
		{
			ok = probes[i].Kind == expectedKind;
		}
		lines.Add((ok ? "PASS " : "FAIL ") + preferred + " ⇒ count=" + probes.Length
			+ " · kinds=" + string.Join(",", Array.ConvertAll(probes, p => p.Kind.ToString())));
	}

	/// <summary>
	/// 按路由声明给出候选：只探测声明后端，⛔ 不再“失败后换别的后端”。
	/// <para>GCU 的 gate 与 marker 属于同一个后端，允许 gate 失败后由 marker 兜底；
	/// 宝龙达/老接口声明失败时如实返回 None，由调用方提示未连接。</para>
	/// </summary>
	internal static MechrevoBackendProbe[] CandidatesFor(MechrevoBackendKind preferred)
	{
		MechrevoBackendProbe baolongda = Candidates[0];
		MechrevoBackendProbe gcuGate = Candidates[1];
		MechrevoBackendProbe legacyMifs = Candidates[2];
		MechrevoBackendProbe gcuMarker = Candidates[3];
		if (preferred == MechrevoBackendKind.Baolongda)
		{
			return new MechrevoBackendProbe[1] { baolongda };
		}
		if (preferred == MechrevoBackendKind.LegacyMifs)
		{
			return new MechrevoBackendProbe[1] { legacyMifs };
		}
        if (preferred == MechrevoBackendKind.XingyaoPmc) return new MechrevoBackendProbe[1] { Candidates[4] };
        if (preferred == MechrevoBackendKind.NucUmiLocal) return new MechrevoBackendProbe[1] { Candidates[5] };
        if (preferred == MechrevoBackendKind.None) return Array.Empty<MechrevoBackendProbe>();
		// GCU 检查只对同方 GCU 声明执行。
		if (preferred == MechrevoBackendKind.Gcu) return new MechrevoBackendProbe[2] { gcuGate, gcuMarker };
		return Array.Empty<MechrevoBackendProbe>();
	}

	/// <summary>
	/// ⭐ 本进程最近一次**实际**探到的后端（未探测/全失败 = <see cref="MechrevoBackendKind.None" />）。
	/// <para>用途：<c>[gate] 机型分类</c> 日志、诊断包、<see cref="MechrevoHw.RouteDeclarationMatchesActual" />
	/// 与路由声明的对比 —— 直接回答"声明的后端 vs 实际跑的后端是否一致"（设计文档 §3.4）。</para>
	/// </summary>
	internal static MechrevoBackendKind LastActualKind => (MechrevoBackendKind)System.Threading.Volatile.Read(ref _lastActualKind);

	private static int _lastActualKind;
	private static int _lastFallbackUsed;
	private static int _lastProbeAttempted;

	/// <summary>最近一次路由是否从“声明后端”换到了别的后端（诊断用，不改变选择）。</summary>
	internal static bool LastFallbackUsed => System.Threading.Volatile.Read(ref _lastFallbackUsed) != 0;

	/// <summary>本进程是否真正执行过后端探测（EC-only 不探测）。</summary>
	internal static bool LastProbeAttempted => System.Threading.Volatile.Read(ref _lastProbeAttempted) != 0;

	internal static (MechrevoBackendKind Kind, object Created) Probe()
	{
		System.Threading.Volatile.Write(ref _lastProbeAttempted, 1);
		BackendRouteDecision decision = BackendRouter.DecideAndLog();
		MechrevoBackendProbe[] candidates = CandidatesFor(decision.Backend);
		// 候选顺序留痕：排障时能看出"为什么先探了某个后端"，也与诊断包里的声明对照。
		StringBuilder order = new StringBuilder();
		for (int i = 0; i < candidates.Length; i++)
		{
			if (i > 0)
			{
				order.Append(" -> ");
			}
			order.Append(candidates[i].Kind);
		}
		Logger.WriteLine("[强化机型分流] 候选顺序=" + order + "（declared=" + decision.Backend + " · rule=#" + decision.RuleIndex + "）");
		List<string> attempts = new List<string>();
		for (int j = 0; j < candidates.Length; j++)
		{
			MechrevoBackendProbe candidate = candidates[j];
			try
			{
				object created = candidate.TryCreate();
				if (created != null)
				{
					LogDeclaredVsActual(decision, candidate.Kind, attempts);
					return (Kind: candidate.Kind, Created: created);
				}
				attempts.Add(candidate.Kind + "=null");
			}
			catch (Exception ex)
			{
				attempts.Add(candidate.Kind + "=throw");
				Logger.WriteLine($"Backend probe failed ({candidate.Kind}): " + ex.Message);
			}
		}
		LogDeclaredVsActual(decision, MechrevoBackendKind.None, attempts);
		return (Kind: MechrevoBackendKind.None, Created: null);
	}

	/// <summary>
	/// ⭐ 声明 vs 实际：一致记一行 Info；**不一致**必须记 <c>WriteError</c>（默认日志级别下也可见），
	/// 并写明"已按实际后端运行、诊断包会记录"——⛔ 不静默换后端（设计文档 §3.4）。
	/// <para><paramref name="attempts" /> 记录声明后端之前失败的候选，用于区分“正常兜底”和“声明探测失败后换后端”。</para>
	/// </summary>
	private static void LogDeclaredVsActual(BackendRouteDecision decision, MechrevoBackendKind actual, IReadOnlyList<string>? attempts = null)
	{
		System.Threading.Volatile.Write(ref _lastActualKind, (int)actual);
		BackendRoute declaredRoute = BackendRouter.ToRoute(decision.Backend);
		BackendRoute actualRoute = BackendRouter.ToRoute(actual);
		bool routeMatches = declaredRoute == actualRoute;
		System.Threading.Volatile.Write(ref _lastFallbackUsed, (!routeMatches && actual != MechrevoBackendKind.None) ? 1 : 0);
		// 只有实际换到另一个后端才算兜底；None 是“声明后端不可用”，不是兜底。
		string fallback = (!routeMatches && actual != MechrevoBackendKind.None && attempts != null && attempts.Count > 0)
			? " · fallback=" + string.Join("; ", attempts)
			: (!routeMatches && actual == MechrevoBackendKind.None && attempts != null && attempts.Count > 0)
				? " · probe_failed=" + string.Join("; ", attempts)
				: "";
		string message = "[强化机型分流] declared=" + decision.Backend + "(rule=#" + decision.RuleIndex + ")"
			+ " · actual=" + actual
			+ " · 一致=" + routeMatches
			+ fallback
			+ " · machine=" + decision.Identity.Summary;
		if (routeMatches)
		{
			Logger.WriteLine(message);
			return;
		}
		Logger.WriteError("[强化机型分流] ⚠️ 路由声明与实际后端不一致 ⇒ 已按实际后端运行（不静默换后端，诊断包会记录）：" + message);
	}
}
