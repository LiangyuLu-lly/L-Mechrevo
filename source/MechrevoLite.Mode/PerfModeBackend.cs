using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MechrevoLite.Display;
using MechrevoLite.Gpu;
using MechrevoLite.Hardware;
using MechrevoLite.Hardware.Architecture;

namespace MechrevoLite.Mode;

internal sealed class PerfModeBackend : IPerfModeBackend
{
	private readonly MechrevoService _service;

	private readonly MechrevoHw _hw;

	// ⭐ 实验（GCU 负偏移）：上一次是否由 NVAPI 负偏移接管（切回时先写 0 清残留）✅
	private bool _gcuNvapiNegativeActive;

	// ⭐ 实验（GCU 字段负偏移）：上一次是否由 GCU 厂商字段接管（切回时 GCU/NVAPI 都写 0）
	private bool _gcuNegativeFieldActive;

	// 本进程是否已用 NVAPI P0 接管超出 GCU 字段范围的偏移；切回 GCU/关闭前必须先清 NVAPI。
	private bool _gcuNvapiActive;

	public PerfModeBackend(MechrevoService service, MechrevoHw hw)
	{
		_service = service ?? throw new ArgumentNullException("service");
		_hw = hw ?? throw new ArgumentNullException("hw");
		_gcuNvapiActive = AppConfig.Get("gpu_oc_nvapi_active", 0) != 0;
	}
	// <para> 每次抑制落一行去重日志；宝龙达/GCU/同方（WujieSmuApu=false）不进入 </para>
	private bool SuppressWujieModeSwitch(string source)
	{
		if (_hw == null || !_hw.SmuCustomApu)
		{
			return false;
		}
		PerfModeDefinition active = PerfModeService.Instance?.Find(PerfModeStore.ActiveModeId);
		if ((object)active == null || !active.IsCustom)
		{
			return false;
		}
		string message = "[perfmode] 无界 APU：当前为自定义档 ⇒ 跳过性能档位下发（来源=" + source + "）";
		if (Logger.TryMarkChanged("wujie-skip-mode-dispatch", message))
		{
			Logger.WriteError(message);
		}
		return true;
	}
	/// <summary>Windows 侧至少两档刷新率；探测失败时保留步骤，交给执行层如实判定。</summary>
	private static bool SupportsWindowsRefreshRate()
	{
		int max = ScreenGateProbe.Win32MaxRefreshRate();
		return max <= 0 || max > ScreenControl.MIN_RATE;
	}

	/// <summary>机型身份里带「无界」/WUJIE：固件没有独立自定义槽位。</summary>
	private static bool NoFirmwareCustomSlotIdentity()
	{
		var caps = MechrevoLite.Contracts.MechrevoDeviceCapabilities.Current;
		string text = ((caps.Model ?? string.Empty) + "|" + (caps.BaseboardProduct ?? string.Empty)
			+ "|" + (caps.SystemFamily ?? string.Empty) + "|" + (caps.SystemSku ?? string.Empty)).ToUpperInvariant();
		return text.Contains("WUJIE") || text.Contains("无界");
	}

	public static PerfModeCapabilities CapabilitiesFrom(MechrevoHw hw)
	{
		ArgumentNullException.ThrowIfNull(hw, "hw");
		// 这里改成 **只读缓存值** IsReadyCached（ 不触发探测）——
		bool wujieApu = hw.WujieSmuApu;
		bool xingyaoApu = hw.XingyaoAmdSmuApu;
		// 启动早期能力位可能还没就绪（wujieApu 暂为 false）：按机型身份兜一层，
		// 否则会走固件槽写入，把 EC 的 0x767/0x706 一起改掉，功能行判据随之变化。
		bool smuCustomApu = wujieApu || xingyaoApu || NoFirmwareCustomSlotIdentity();
		// 星耀 Intel PTL：没有 GCU 固件槽，自定义 PL1/PL2 走本机 MSR。
		bool intelXingyaoMsr = MechrevoLite.Hardware.CpuVendor.IsIntel
			&& MechrevoLite.Hardware.XingyaoPmc2.IsXingyaoPlatform()
			&& !hw.IsNucUmiFamily;
		// 宝龙达 30 系保持原「只读缓存」判据（行为逐位不变）
		bool smuReady = ((hw.IsBaolongda30Series || MechrevoLite.Hardware.CustomModeRoute.DeclaredSmu) && SmuAvailability.IsReadyCached) || (smuCustomApu && SmuAvailability.IsReady);
		// 风扇曲线入口：GCU 回传过风扇表、无界 SMU、五点表、或同方 EC 直连（曲线走本机风扇表，不需要 GCU 在线）。
		// 原来只判前三条 ⇒ EC 直连机器在 GCU 不可用后入口直接消失（曲线其实写得进去）。
		// ⚠️ 不能用 hw.IsConnected：它判的是 GCU/MQTT 连着，EC 直控机器恰好是 false。
		bool fanCurveEcLocal = !hw.UsesBaolongda && MechrevoLite.Hardware.GcuEcMode.IsEcMode
			&& MechrevoLite.Hardware.AcpiDriverEc.IsAvailable();
		bool fanCurveDeclared = !MechrevoLite.Hardware.DeclarationRuntime.Flag("fanCurve", "disabled");
		bool fanCurveGcu = hw.IsTongfangFamily && hw.IsGcuConnected
			&& FeatureGate.ResolveSupportOrLegacy(FeatureId.FanCurve, hw, hw.FanCurveSeen);
		bool fanCurveSupported = fanCurveDeclared
			&& (hw.IsTongfangFamily && hw.IsGcuConnected
				? fanCurveGcu
				: hw.FanCurveSeen || hw.WujieSmuApu || MechrevoLite.Hardware.EcFanFivePoint.InUse || fanCurveEcLocal);
		string fanGateText = "[fan] 曲线入口判定：声明未禁用=" + fanCurveDeclared + " · GCU 风扇表=" + hw.FanCurveSeen
			+ " · GCU 曲线能力=" + fanCurveGcu + " · 无界SMU=" + hw.WujieSmuApu + " · 五点表=" + MechrevoLite.Hardware.EcFanFivePoint.InUse
			+ " · EC模式=" + MechrevoLite.Hardware.GcuEcMode.IsEcMode
			+ " · EC可访问=" + MechrevoLite.Hardware.AcpiDriverEc.IsAvailable()
			+ " · 非宝龙达=" + !hw.UsesBaolongda
			+ " ⇒ 显示入口=" + fanCurveSupported;
		if (Logger.TryMarkChanged("fancurve-gate", fanGateText))
		{
			Logger.WriteError(fanGateText);
		}
		return new PerfModeCapabilities
		{
			UsesAmdPowerFields = hw.UsesAmdPowerFields,
			// SMU 机型（无界/星耀 APU）的 PL1/PL2/温度墙走本机 SMU，不依赖 GCU 能力位；
			// 否则这里全判 false ⇒ 规划器一条功耗步骤都不生成 ⇒ 点应用等于什么都没下发。
			SupportsPl1 = intelXingyaoMsr || smuCustomApu || hw.Pl1Adjustable,
			SupportsPl2 = intelXingyaoMsr || smuCustomApu || hw.Pl2Adjustable,
			SupportsPl4 = hw.Pl4Adjustable,
			SupportsTcc = intelXingyaoMsr || smuCustomApu || hw.TccAdjustable || hw.UsesBaolongda,
			SupportsTgp = hw.GpuTgpAdjustable,
			SupportsDynamicBoost = hw.GpuDynamicBoostAdjustable,
			SupportsGpuOverclock = hw.SupportsGpuOverclock,
			// 无界 APU：强冷走 GCU 同通道 ⇒ 先按支持处理（曲线窗口再用 IsGcuConnected 兜底）
			// 声明里 disabled=1 的机型不提供风扇曲线入口（没有可写曲线表时界面不该露出按钮）。
			SupportsFanCurve = fanCurveSupported,
			// 强冷是否支持由后端声明决定；具体走哪一路由 SwitchFanBoost 按后端分派。
			// ⚠️ 必须与界面可见性同一判据：入口露出来（含 EC 直连强冷位）就必须能下发，
			//    否则表现为「打开没反应」——档位里存了强冷，应用时这一步被整条跳过。
			SupportsFanBoost = FeatureGate.ResolveSupportOrLegacy(FeatureId.FanBoost, hw, hw.SupportsFanBoost)
				|| hw.SupportsFanBoostQuickSwitch,
			SupportsFanSwitchSpeed = hw.SupportsFanSwitchSpeed,
			// 2026-10-15（用户拍板：刷新率这条**整个改走 Windows API**，不再依赖 GCU）：
			// 原来判的是 GCU 能力位 + 固件的「自动刷新率」字段（`hw.SupportsDisplayRefresh && !hw.DcHz`）
			// ⇒ 非 GCU 机型（老接口 / 将来宝龙达）永远拿不到这一步。
			// 现在判据 = **Win32 侧到底有没有可切的档位**（内屏实测最大档 > MIN_RATE ⇒ 至少两档），
			// 并保留"自动刷新率开着时不做固定档"这条语义 —— 但改读**我们自己的**配置键 `screen_auto`。
			SupportsRefreshRate = SupportsWindowsRefreshRate() && !AppConfig.Is("screen_auto"),
			SupportsTurboSubMode = (hw.Capabilities.SilentTurboAvailability == FeatureAvailability.Supported),
			// ⭐⭐ 2026-10-16（宝龙达 · 自定义档诚实性）：⭐ 固件自定义档【只有 GCU 后端能写】✅。
			//   ⭐ 依据：⭐ 档位步 `SwitchFirmwareSlot` ⇒ `MechrevoService.SwitchCustomProfileWithResend`（⭐ `:768`/`:801`
			//     两道 `!IsGcuConnected` 闸 ❌）· ⭐ 字段步 `WriteFirmwareField` ⇒ `SetCustomDetail`（⭐ 同样是 MQTT ❌）
			//   ⭐ 真机日志（⭐ 宝龙达 `MRID6-23` ✅）：⭐ `SwitchCustomProfile: GCU 未连接` ＋ `SwitchFirmwareSlot:0 -> Failed` ⚠️
			//   ⇒ ⭐ 所以按后端【如实申报】：⭐ 宝龙达 ⇒ false ⇒ ⭐ 规划器不生成那两步 ✅
			//      ⇒ ⭐ 不再出现"注定失败"的档位步（⭐ 它会让 Runner 提前 break、把后面所有步骤一起废掉 ❌）✅
			//   ⚠️ 非宝龙达 ⇒ `UsesBaolongda == false` ⇒ true ⇒ ⭐ 步骤列表【一个字节都不变】✅
			SupportsFirmwareSlot = !hw.UsesBaolongda && !smuCustomApu && !intelXingyaoMsr,
			// 2026-10-16（宝龙达 · 自定义档 · 功耗墙真下发）： 功耗墙三项（PL1 / PL2 / 温度墙）
			SupportsWmiPowerFields = hw.UsesBaolongda || smuCustomApu || intelXingyaoMsr,
			// 本后端自定义档的功耗**到底走不走 SMU** —— 唯一判据 PerfModeCapabilities.UsesSmuForCustomPower
			SupportsSmuPowerControls = PerfModeCapabilities.UsesSmuForCustomPower(hw.UsesBaolongda, hw.IsBaolongda30Series, smuReady, smuCustomApu),
			// 非宝龙达 ⇒ false ⇒ 规划器行为**逐位不变** （GCU 机型那条 WriteFirmwareField 路径照旧）。
			WujieSmuLocalOnly = smuCustomApu,
			SupportsDirectGpuOverclock = hw.UsesBaolongda
		};
	}

	private static long _wujieTurboSentAt;

	/// <summary>2026-10-21（本机）：无界目标功耗 &gt; 60W 时，先切狂暴模式再下发 SMU；已在狂暴/刚切过则不重复发。</summary>
	public async Task<bool> EnsureWujieHighPowerModeAsync(CancellationToken ct)
	{
		if (_hw == null || (!_hw.WujieSmuApu && !_hw.XingyaoAmdSmuApu))
		{
			return true;
		}
		int op = _hw.OperatingMode;
		if (op == 2)
		{
			if (Logger.TryMarkChanged("wujie-turbo-already", "1"))
			{
				Logger.WriteError("[perfmode] 无界：当前已在狂暴模式（OP=2）⇒ 不重复下发档位命令");
			}
			return true;
		}
		long last = Interlocked.Read(ref _wujieTurboSentAt);
		if (last != 0 && Environment.TickCount64 - last < 10000)
		{
			return true;
		}
		Interlocked.Exchange(ref _wujieTurboSentAt, Environment.TickCount64);
		Logger.WriteError("[perfmode] 无界：目标功耗 ≥ 60W ⇒ 先切狂暴模式再下发 SMU（当前 OP=" + op + "）");
		MechrevoService.ModeSwitchResult result = await _service.SwitchMode(1).ConfigureAwait(continueOnCapturedContext: false);
		Logger.WriteError("[perfmode] 无界：切狂暴模式结果=" + result);
		if (result != MechrevoService.ModeSwitchResult.Ok)
		{
			return false;
		}
		await Task.Delay(300, ct).ConfigureAwait(continueOnCapturedContext: false);
		return true;
	}

	public async Task<bool> SwitchBuiltInAsync(PerfModeKind kind, CancellationToken ct)
	{
		if (SuppressWujieModeSwitch("应用/对账"))
		{
			return true;
		}
		return await _service.SwitchMode(PerfModeMapping.ToServiceMode(kind)) == MechrevoService.ModeSwitchResult.Ok;
	}

	public Task<bool> SwitchTurboSubModeAsync(bool silent, CancellationToken ct)
	{
		if (SuppressWujieModeSwitch("应用/对账"))
		{
			return Task.FromResult(result: true);
		}
		return _service.SwitchTurboSubMode(silent, ct);
	}

	public Task<bool> SwitchFirmwareSlotAsync(int slotIndex, CancellationToken ct)
	{
		if (SuppressWujieModeSwitch("应用/对账"))
		{
			return Task.FromResult(result: true);
		}
		return _service.SwitchCustomProfileWithResend(slotIndex, ct);
	}

	public Task<bool> WriteDetailFieldAsync(string wireKey, string value, CancellationToken ct)
	{
		// ⭐ Wujie 自定义档：PL/温度墙/STAPM 走本机 SMU（由 SetCustomDetail 内部分派），其余固件字段一律不发 ✅
		if (SuppressWujieModeSwitch("应用/固件字段") && wireKey != "PL1" && wireKey != "PL2" && wireKey != "CpuTccOffset" && wireKey != "SmuStapmTimeSeconds" && wireKey != "SmuSlowLimit" && wireKey != "SmuSlowTimeSeconds" && wireKey != "SmuFastTimeSeconds")
		{
			return Task.FromResult(result: true);
		}
		// 2026-10-21：温度墙越界值夹回当前范围（旧存档/换 CPU 后），避免 reconcile 被 capability 拒绝
		if (wireKey == "CpuTccOffset" && int.TryParse(value, out int tccWall)
			&& _hw.IsGcuConnected && !_hw.UsesAmdPowerFields
			&& _hw.TccMaximum > _hw.TccMinimum)
		{
			int clamped = Math.Clamp(tccWall, _hw.TccMinimum, _hw.TccMaximum);
			if (clamped != tccWall)
			{
				Logger.WriteLine("[tcc] 温度墙越界 " + tccWall + "℃ ⇒ 夹回范围 [" + _hw.TccMinimum + ".." + _hw.TccMaximum + "] 的 " + clamped + "℃");
				value = clamped.ToString();
			}
		}
		// EC 直连：显卡功耗/动态加速走本地 EC 通道（GCU 不在时 SetCustomDetail 必然失败）。
		if (MechrevoLite.Hardware.GcuEcMode.IsEcMode && !_hw.IsGcuConnected
			&& (wireKey == "GpuDynamicBoost" || wireKey == "GpuConfigurableTGPTarget" || wireKey == "GpuDynamicBoostSwitch"))
		{
			return Task.FromResult(ApplyEcGpuPower(wireKey, value));
		}
		return _service.SetCustomDetail(new Dictionary<string, string> { [wireKey] = value });
	}

	/// <summary>EC 直连下的显卡基础功耗/动态加速下发（三个字段一次写全，带读回校验）。</summary>
	private bool ApplyEcGpuPower(string wireKey, string value)
	{
		try
		{
			PerfModeService? perf = PerfModeService.Instance;
			PerfModeDefinition? mode = perf?.Find(perf.DisplayedModeId ?? string.Empty) ?? perf?.Find(perf.ActiveModeId ?? string.Empty);
			PerfModeSettings settings = mode?.Settings ?? new PerfModeSettings();
			int tgp = settings.GpuTgp.GetValueOrDefault();
			int dbWatts = settings.GpuDynamicBoost.GetValueOrDefault();
			bool dbOn = settings.GpuDynamicBoostOn == true;
			if (wireKey == "GpuConfigurableTGPTarget" && int.TryParse(value, out int parsedTgp))
			{
				tgp = parsedTgp;
			}
			else if (wireKey == "GpuDynamicBoost" && int.TryParse(value, out int parsedDb))
			{
				dbWatts = parsedDb;
			}
			else if (wireKey == "GpuDynamicBoostSwitch")
			{
				dbOn = value == "1";
			}
			bool ok = EcGpuPower.TryApply(_hw, tgp, dbWatts, dbOn, out string detail);
			Logger.WriteError("[perfmode] EC 直连显卡功耗应用 ok=" + ok + " · " + detail);
			return ok;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[perfmode] EC 直连显卡功耗应用异常：" + ex.Message);
			return false;
		}
	}

	public async Task<bool> WriteFanCurveAsync(bool cpu, int[] duty, CancellationToken ct)
	{
		try
		{
			// ⭐⭐ 2026-10-17（宝龙达 · 自定义档风扇曲线）：⭐ 没有 GCU ⇒ 不写固件表，
			//   改成"占空比 % → RPM → 存进 BaolongdaFanCurveStore 并启用"（本机 3 s 软件闭环下发 20/21）✅
			//   ⚠️ 非宝龙达仍走原来的 `SetFanCurve`（GCU）⇒ 逐位不变 ✅
			if (_hw.UsesBaolongda)
			{
				return ApplyBaolongdaFanCurve(cpu, duty);
			}
			// 曲线统一下发：由 FanCurveChannel 按后端分类选通道
			//（无界 EC 表 / NUC·UMI 与同方 EC 整表 / 同方 GCU），这里不再判断机型。
			string? storedModeId = FanCurveTargetModeId;
			PerfModeSettings? stored = string.IsNullOrWhiteSpace(storedModeId) ? null : PerfModeStore.LoadSettings(storedModeId);
			FanCurveRequest request = new FanCurveRequest(
				cpu ? duty : null,
				cpu ? null : duty,
				cpu ? stored?.CpuCurveTemps : null,
				cpu ? null : stored?.GpuCurveTemps,
				Independent: AppConfig.Is("wujie_fan_independent"),
				RampEnabled: stored?.FanSwitchSpeedOn == true,
				RampMs: stored?.FanSwitchSpeedMs ?? 300);
			FanCurveOutcome outcome = await MechrevoLite.Hardware.FanCurveChannel.ApplyAsync(_hw, request, ct)
				.ConfigureAwait(continueOnCapturedContext: false);
			Logger.WriteLine("[fan] 曲线下发（" + (cpu ? "CPU" : "GPU") + " · " + outcome.Writer + "）⇒ "
				+ (outcome.Applied ? "已应用" : "未应用") + " · " + outcome.Detail);
			return outcome.Applied;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModeBackend.WriteFanCurve(" + (cpu ? "CPU" : "GPU") + ") failed: " + ex.Message);
			return false;
		}
	}

	/// <summary>
	/// ⭐⭐ 2026-10-17（宝龙达 · 自定义档风扇曲线）：⭐ 把"16 点占空比 %"换成 RPM 存进
	/// <see cref="BaolongdaFanCurveSettings" /> 并**启用**（3 s 定时器按它下发功能号 20/21）✅
	/// <para>⚠️ 通道映射（owner 已确认）：<c>ch0 = FanType 0 = GPU</c> · <c>ch1 = FanType 1 = CPU</c>
	/// ⇒ `cpu=true` 写 ch1、`cpu=false` 写 ch0 ✅</para>
	/// <para>⚠️ 换算分母用**存档里的** <c>MinRpm/MaxRpm</c>（与曲线窗口同一判据），⛔ 不另编一个分母 ✅</para>
	/// <para>⚠️ 存档读不懂（旧格式）⇒ 返回 false，⛔ 不拿默认值顶替 ✅</para>
	/// </summary>
	// 本次下发所属的档位；风扇曲线必须写到这个档，不能拿当前活动档顶替。
	internal string? FanCurveTargetModeId { get; set; }

	// 本次下发是否就是“切到这个档”；激活时 ActiveModeId 还没写，必须用这个标记接管曲线。
	internal bool FanCurveTargetWillActivate { get; set; }

	private bool ApplyBaolongdaFanCurve(bool cpu, int[] dutyPercent)
	{
		if (dutyPercent == null || dutyPercent.Length != 16)
		{
			return false;
		}
		BaolongdaFanCurveSettings current = _hw.LoadBaolongdaFanCurve(FanCurveTargetModeId);
		if (current.IsUnreadableArchive)
		{
			Logger.WriteLine("[fan] 宝龙达本地曲线：⚠️ 存档读不懂 ⇒ 本轮跳过曲线（⛔ 不拿默认值顶替，也不把整档判失败）");
			return true;
		}
		int min = current.MinRpm;
		int max = current.MaxRpm;
		double span = Math.Max(0, max - min);
		int[] rpms = new int[dutyPercent.Length];
		for (int i = 0; i < dutyPercent.Length; i++)
		{
			int pct = Math.Clamp(dutyPercent[i], 0, 100);
			rpms[i] = min + (int)Math.Round(pct * span / 100.0);
		}
		BaolongdaFanCurveSettings next = new BaolongdaFanCurveSettings
		{
			Enabled = true,
			FormatVersion = current.FormatVersion,
			// 双风扇联动开关随曲线一起保存（ 写档位曲线不能顺手把它改回默认）
			SyncEnabled = current.SyncEnabled,
			HysteresisC = current.HysteresisC,
			IntervalMs = current.IntervalMs,
			MinRpm = current.MinRpm,
			MaxRpm = current.MaxRpm,
			Channel0Temperatures = current.Channel0Temperatures,
			Channel0Rpms = cpu ? current.Channel0Rpms : rpms,
			Channel1Temperatures = current.Channel1Temperatures,
			Channel1Rpms = cpu ? rpms : current.Channel1Rpms
		};
		// ⭐⭐ 2026-10-18（多自定义档各自曲线）：⭐ 写回**本次下发目标档**对应存档（旧全局作为兜底）✅
		string modeId = !string.IsNullOrWhiteSpace(FanCurveTargetModeId)
			? FanCurveTargetModeId
			: (PerfModeService.Instance?.ActiveModeId ?? "default");
		bool activeNow = string.Equals(modeId, PerfModeService.Instance?.ActiveModeId, StringComparison.Ordinal);
		bool activationPending = FanCurveTargetWillActivate && !activeNow;
		bool ok;
		string state;
		if (activationPending)
		{
			ok = _hw.SaveBaolongdaFanCurveOnly(modeId, next);
			state = "激活目标档·稍后接管";
		}
		else if (activeNow)
		{
			ok = _hw.SaveBaolongdaFanCurve(modeId, next);
			state = "活动档·立即接管";
		}
		else
		{
			ok = _hw.SaveBaolongdaFanCurveOnly(modeId, next);
			state = "非活动档·仅保存";
		}
		Logger.WriteLine($"[fan] 宝龙达本地曲线：档位={modeId} · {state}"
			+ $" · {(cpu ? "CPU/ch1" : "GPU/ch0")} · {min}~{max} RPM · enabled=true ⇒ ok={ok}");
		return ok;
	}
	// （显卡功耗上限）： 走本机 **NVML**（nvmlDeviceSetPowerManagementLimit）
	public Task<bool> ApplyGpuPowerLimitAsync(int watts, CancellationToken ct)
	{
		bool ok = NvmlHelper.TrySetPowerLimitWatts(watts, out int applied);
		Logger.WriteLine($"[gpu-power] 设功耗上限 {watts}W ⇒ ok={ok} · 回读={applied}W");
		if (ok && Math.Abs(applied - watts) > 1)
		{
			Logger.WriteError("[gpu-power] 请求 " + watts + "W 被驱动钳制为 " + applied + "W（如实记录实际值）");
		}
		return Task.FromResult(ok);
	}

	public async Task<bool> ApplyGpuOverclockAsync(bool on, int core, int memory, CancellationToken ct)
	{
		// 走的是厂商 MQTT LCHWOC 字段，必然失败（本机实测：核心滑块值恒 0）。
		if (_hw.UsesBaolongda || (MechrevoLite.Hardware.GcuEcMode.IsEcMode && !_hw.IsGcuConnected))
		{
			int targetCore = (on ? core : 0);
			int targetMemory = (on ? memory : 0);
			// （本机：「显卡超频设置了但频率没变化」· 可观测性②）
			Logger.WriteError("[gpu-oc] 应用入口（宝龙达 ⇒ NVAPI P0）：on=" + on + " · 请求 core=" + core + " mem=" + memory + "MHz"
				+ " ⇒ 目标 core=" + targetCore + " mem=" + targetMemory + "MHz");
			// 真机日志里会出现"写成功但验证读不到"的假象（ 不是写失败，是回读后端没起）。
			bool readbackReady = _hw.EnsureDirectGpuOverclock();
			if (!readbackReady)
			{
				// ⭐ 失败要可见（原来 Ensure 只写 info 级日志 ⇒ 默认「仅错误」看不到）✅
				Logger.WriteError("[gpu-oc] ⚠️ EnsureDirectGpuOverclock=false ⇒ 驱动回读后端未就绪"
					+ "（NVAPI P0 写入通路不依赖它，下面照写；`VerifyAsync` 的回读校验会按\"读不到\"处理）");
			}
			bool ok = NvapiPStates.TrySetP0Offsets(targetCore, targetMemory, out int appliedCore, out int appliedMemory);
			string detail = NvapiPStates.LastError;
			// ⭐ 写后回读值**原样进日志**（⭐ 本机需要凭这一行判断"到底写没写进去"）✅
			Logger.WriteError($"[gpu-oc] 宝龙达 NVAPI P0：请求 core={targetCore} mem={targetMemory} MHz"
				+ $" ⇒ ⭐ 写成功={ok} · 驱动回读 core={appliedCore} mem={appliedMemory} MHz"
				+ $" · 回读后端就绪={readbackReady}"
				+ (string.IsNullOrEmpty(detail) ? "" : " · " + detail));
			// ⭐ 再单独比一次"配置目标 vs 驱动回读值"：⭐ 一致 = 已生效；不一致 = 如实报失败（⛔ 不假装）✅
			bool confirmed = ok && appliedCore == targetCore && appliedMemory == targetMemory;
			if (ok && !confirmed)
			{
				Logger.WriteError($"[gpu-oc] ⚠️ 驱动接受了写入，但回读与目标不一致：目标 core={targetCore} mem={targetMemory}"
					+ $" · 回读 core={appliedCore} mem={appliedMemory} MHz ⇒ 如实按失败处理");
			}
			return confirmed;
		}
			// （本机：看看 GCU 厂商字段本身能不能写负值）：先打印厂商范围（只读、去重）
		if (!_hw.UsesBaolongda && _hw.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu)
		{
			string vendorRange = "[gpu-oc] 厂商字段范围：core=" + _hw.GpuCoreOffsetMinimum + ".." + _hw.GpuCoreOffsetMaximum
				+ " · mem=" + _hw.GpuMemoryOffsetMinimum + ".." + _hw.GpuMemoryOffsetMaximum;
			if (Logger.TryMarkChanged("gpu-oc-vendor-field-range", vendorRange))
			{
				Logger.WriteError(vendorRange);
			}
		}
		int expCoreMin = 0;
		int expCoreMax = 0;
		int expMemMin = 0;
		int expMemMax = 0;
		bool nvapiExperiment = AppConfig.Get("gpu_oc_nvapi_for_gcu", 0) != 0
			&& !_hw.UsesBaolongda
			&& _hw.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu
			&& NvapiPStates.TryGetP0OffsetRange(out expCoreMin, out expCoreMax, out expMemMin, out expMemMax);
		bool negativeRequest = on && (core < 0 || memory < 0);
		// （实验：GCU 厂商字段直写负值）： **当前 GCU 机型负值走 WriteFirmwareField 原路径（14:02 实测 -95 Confirmed）**，本段是**死路径/未来兜底**，默认关闭（gpu_oc_gcu_negat
		bool gcuNegativeFieldExperiment = AppConfig.Get("gpu_oc_gcu_negative_field", 0) != 0
			&& !_hw.UsesBaolongda
			&& _hw.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu;
		if (gcuNegativeFieldExperiment && negativeRequest)
		{
			// ① 先尝试 GCU 厂商字段直写（core/mem 都是请求的负值）
			await _service.ApplyGcuGpuOverclock(true, core, memory).ConfigureAwait(continueOnCapturedContext: false);
			await Task.Delay(700).ConfigureAwait(continueOnCapturedContext: false);
			int gcuCore = _hw.GpuCoreClockOffset;
			int gcuMem = _hw.GpuMemClockOffset;
			bool gcuMatch = gcuCore == core && gcuMem == memory;
			Logger.WriteError("[gpu-oc] 实验：GCU 字段写 core=" + core + " mem=" + memory
				+ " ⇒ 回读 core=" + gcuCore + " mem=" + gcuMem
				+ (gcuMatch ? " ⇒ 成功（路径=GCU，已清 NVAPI 残留）" : "（被夹回/忽略）⇒ 回退 NVAPI"));
			if (gcuMatch)
			{
				// ⭐ 成功走 GCU ⇒ 把 NVAPI 偏移清零，避免两套叠加 ✅
				List<KeyValuePair<string, string>> clearNvapi = new List<KeyValuePair<string, string>>(2)
				{
					new KeyValuePair<string, string>("GpuCoreClockOffsetOC", "0"),
					new KeyValuePair<string, string>("GpuMemoryClockOffsetOC", "0")
				};
				await _hw.ApplyGpuOverclockAsync(clearNvapi, ct).ConfigureAwait(continueOnCapturedContext: false);
				_gcuNegativeFieldActive = true;
				_gcuNvapiNegativeActive = false;
				return true;
			}
		}
		if (nvapiExperiment && negativeRequest)
		{
			Logger.WriteError("[gpu-oc] 实验：同方 GCU 机型启用 NVAPI 负偏移（范围 core=" + expCoreMin + ".." + expCoreMax
				+ " · mem=" + expMemMin + ".." + expMemMax + " · 写路径=NVAPI）");
			List<KeyValuePair<string, string>> nvapiFields = new List<KeyValuePair<string, string>>(2)
			{
				new KeyValuePair<string, string>("GpuCoreClockOffsetOC", core.ToString()),
				new KeyValuePair<string, string>("GpuMemoryClockOffsetOC", memory.ToString())
			};
			bool nvapiOk = await _hw.ApplyGpuOverclockAsync(nvapiFields, ct).ConfigureAwait(continueOnCapturedContext: false);
			_hw.EnsureDirectGpuOverclock();
			_hw.TryGetDirectGpuOverclockReadback(out int rbCore, out int rbMem);
			Logger.WriteError("[gpu-oc] 实验：负偏移下发 core=" + core + " mem=" + memory + " ⇒ NVAPI 回读 core=" + rbCore
				+ " mem=" + rbMem + (nvapiOk ? " ✅" : " ❌（如实报失败）"));
			_gcuNvapiNegativeActive = nvapiOk;
			if (nvapiOk)
			{
				AppConfig.Set("gpu_oc_nvapi_active", 1);
				AppConfig.Flush();
			}
			return nvapiOk;
		}
		if (_gcuNegativeFieldActive && !negativeRequest)
		{
			// ⭐ 从 GCU 负偏移切回 0/正值：GCU 字段按本次请求写（下面原路径），NVAPI 清零已在原逻辑；这里补日志 ✅
			Logger.WriteError("[gpu-oc] 实验：从 GCU 负偏移切回（core=" + core + " mem=" + memory + "）⇒ GCU 字段按本次请求写 0/正值");
			_gcuNegativeFieldActive = false;
		}
		// 只要上次负偏移由 NVAPI 接管过就清零；GCU 字段 0/正值由下面原路径写
		if (_gcuNvapiNegativeActive)
		{
			// ⭐ 从负值切回 0/正值：先用 NVAPI 写 0 清残留降频，再走原 GCU 字段路径 ✅
			Logger.WriteError("[gpu-oc] 实验：从负偏移切回 ⇒ 先 NVAPI 写 0 清残留（core=0 mem=0），再走 GCU 字段");
			List<KeyValuePair<string, string>> clearFields = new List<KeyValuePair<string, string>>(2)
			{
				new KeyValuePair<string, string>("GpuCoreClockOffsetOC", "0"),
				new KeyValuePair<string, string>("GpuMemoryClockOffsetOC", "0")
			};
			await _hw.ApplyGpuOverclockAsync(clearFields, ct).ConfigureAwait(continueOnCapturedContext: false);
			_gcuNvapiNegativeActive = false;
			AppConfig.Set("gpu_oc_nvapi_active", 0);
			AppConfig.Flush();
		}
		if (on && !_hw.UsesBaolongda)
		{
			int reqCore = core;
			int reqMem = memory;
			bool coreOut = _hw.GpuCoreOffsetMaximum > _hw.GpuCoreOffsetMinimum
				&& (core > _hw.GpuCoreOffsetMaximum || core < _hw.GpuCoreOffsetMinimum);
			bool memOut = _hw.GpuMemoryOffsetMaximum > _hw.GpuMemoryOffsetMinimum
				&& (memory > _hw.GpuMemoryOffsetMaximum || memory < _hw.GpuMemoryOffsetMinimum);
			if (coreOut || memOut)
			{
				// 超出 GCU 厂商字段范围：固件不会接受，改走 NVAPI P0 偏移（NVML 无置频接口）。
				bool nvapiOk = NvapiPStates.TrySetP0Offsets(core, memory, out int appliedCore, out int appliedMemory);
				Logger.WriteError("[gpu-oc] 超出 GCU 字段范围 ⇒ NVAPI P0 core=" + core + " mem=" + memory
					+ " ⇒ ok=" + nvapiOk + " 回读=" + appliedCore + "/" + appliedMemory);
				if (nvapiOk)
				{
					// 清掉 GCU 字段/开关，避免两套叠加。
					await _service.ApplyGcuGpuOverclock(false, 0, 0).ConfigureAwait(continueOnCapturedContext: false);
					_gcuNvapiActive = true;
					AppConfig.Set("gpu_oc_nvapi_active", 1);
					return true;
				}
				Logger.WriteError("[gpu-oc] NVAPI P0 也失败 ⇒ 回退 GCU 字段钳制");
			}
			if (_hw.GpuCoreOffsetMaximum > _hw.GpuCoreOffsetMinimum)
			{
				core = Math.Clamp(core, _hw.GpuCoreOffsetMinimum, _hw.GpuCoreOffsetMaximum);
			}
			if (_hw.GpuMemoryOffsetMaximum > _hw.GpuMemoryOffsetMinimum)
			{
				memory = Math.Clamp(memory, _hw.GpuMemoryOffsetMinimum, _hw.GpuMemoryOffsetMaximum);
			}
			if (core != reqCore || memory != reqMem)
			{
				Logger.WriteError("[gpu-oc] GCU 字段超范围 ⇒ 钳制 core " + reqCore + "→" + core
					+ " mem " + reqMem + "→" + memory + "（范围 core=" + _hw.GpuCoreOffsetMinimum + ".." + _hw.GpuCoreOffsetMaximum
					+ " mem=" + _hw.GpuMemoryOffsetMinimum + ".." + _hw.GpuMemoryOffsetMaximum + "）");
			}
		}
		if (_gcuNvapiActive)
		{
			if (!TryClearNvapiResidue("从 NVAPI P0 切回 GCU/关闭"))
			{
				return false;
			}
		}
		return await _service.ApplyGcuGpuOverclock(on, core, memory).ConfigureAwait(continueOnCapturedContext: false);
	}

	/// <summary>清掉跨进程遗留的 NVAPI P0 偏移；失败保留标志供下次重试。</summary>
	internal bool TryClearNvapiResidue(string reason)
	{
		if (!_gcuNvapiActive && AppConfig.Get("gpu_oc_nvapi_active", 0) == 0)
		{
			return true;
		}
		bool cleared = NvapiPStates.TrySetP0Offsets(0, 0, out int core, out int memory);
		Logger.WriteError("[gpu-oc] 清 NVAPI 残留（" + reason + "）⇒ ok=" + cleared + " 回读=" + core + "/" + memory);
		if (!cleared)
		{
			_gcuNvapiActive = true;
			return false;
		}
		_gcuNvapiActive = false;
		AppConfig.Set("gpu_oc_nvapi_active", 0);
		AppConfig.Flush();
		return true;
	}

	public Task<bool> SetSlotNameAsync(string name, CancellationToken ct)
	{
		return _service.SetCustomProfileName(name);
	}

	public Task<bool> SetFanBoostAsync(bool on, CancellationToken ct)
	{
		// 宝龙达没有 GCU FanBoost 状态位，不能拿 _hw.FanBoost 判断是否已应用。
		// 同理：本地 EC 通道（无 GCU）的强冷状态由 EC 位自己回答，用 GCU 的 FanBoost 字段比对
		// 会把「要关」判成「已经是关」而整条不下发，外面的强冷就一直不灭。
		if (_hw.UsesBaolongda || !_hw.IsGcuConnected || _hw.FanBoost != on)
		{
			return _service.SwitchFanBoost(on);
		}
		return Task.FromResult(result: true);
	}

	public Task<bool> SetRefreshRateAsync(int hz, CancellationToken ct)
	{
		// 2026-10-15（用户拍板：刷新率这条整个改走 Windows API）：不再下发 GCU 的 GPU_HZSETTING。
		// 唯一动作 = ScreenControl.SetScreen(hz) ⇒ ScreenNative.SetRefreshRate ⇒ ChangeDisplaySettingsEx；
		// 回读也用 Win32（EnumDisplaySettingsEx），±2Hz 视为同一档（规避 59.94 取整）。
		try
		{
			string screen = ScreenNative.FindLaptopScreen(log: false);
			int current = ScreenNative.GetRefreshRate(screen);
			if (current > 0 && Math.Abs(current - hz) <= 2)
			{
				return Task.FromResult(result: true);
			}
			bool sent = ScreenControl.SetScreen(hz);
			int readback = ScreenNative.GetRefreshRate(screen);
			if (readback > 0)
			{
				return Task.FromResult(Math.Abs(readback - hz) <= 2);
			}
			// 回读不可用：以 ChangeDisplaySettings 的返回码为准，交给 Verify=null 走 Sent。
			Logger.WriteLine("[display] 刷新率回读不可用 ⇒ 以设置返回码为准 hz=" + hz + " ok=" + sent);
			return Task.FromResult(sent);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("PerfModeBackend.SetRefreshRate(" + hz + ") failed: " + ex.Message);
			return Task.FromResult(result: false);
		}
	}

	public bool SetPowerPlan(string guid)
	{
		return WinPowerPlan.SetActivePlan(guid);
	}

	public bool SetCpuBoost(int index)
	{
		return WinPowerPlan.SetBoost(index);
	}

	public bool SetProcessorMaxFreq(int acMhz, int dcMhz)
	{
		return PowerNative.SetProcessorMaxFreq(acMhz, dcMhz);
	}

	public bool SetPowerOverlay(int mode)
	{
		PowerOverlayResult powerOverlayResult = PowerNative.SetOverlayConfirmed(mode);
		if (powerOverlayResult == PowerOverlayResult.Confirmed || (uint)(powerOverlayResult - 2) <= 1u)
		{
			return true;
		}
		return false;
	}

	public Task DelayAsync(int milliseconds, CancellationToken ct)
	{
		return Task.Delay(milliseconds, ct);
	}

	public async Task<bool?> VerifyAsync(PerfApplyStep step, CancellationToken ct)
	{
		switch (step.Verify)
		{
		case PerfApplyVerify.ModeReadback:
			return await VerifyModeAsync(step, ct).ConfigureAwait(continueOnCapturedContext: false);
		case PerfApplyVerify.PowerOverlay:
			return PowerNative.IsOverlayActive(step.Number);
		case PerfApplyVerify.PowerPlan:
		{
			string activePlan = WinPowerPlan.GetActivePlan();
			return (activePlan.Length == 0) ? ((bool?)null) : new bool?(string.Equals(activePlan, step.Value, StringComparison.OrdinalIgnoreCase));
		}
		case PerfApplyVerify.CpuBoost:
		{
			int ac;
			int dc;
			return WinPowerPlan.TryGetBoost(out ac, out dc) ? new bool?(ac == step.Number && dc == step.Number) : ((bool?)null);
		}
		case PerfApplyVerify.ProcessorMaxFreq:
		{
			if (!PowerNative.TryGetProcessorMaxFreq(out int acNow, out int dcNow))
			{
				return null;
			}
			int wantAc = step.Number;
			int wantDc = ((step.Curve != null && step.Curve.Length != 0) ? step.Curve[0] : step.Number);
			bool acOk = (wantAc < 0) || (acNow == wantAc);
			bool dcOk = (wantDc < 0) || (dcNow == wantDc);
			return acOk && dcOk;
		}
		case PerfApplyVerify.RefreshRate:
		{
			// 2026-10-15（刷新率整条改走 Windows API）：回读也走 Win32 —— 原来读 GCU 的 `_hw.CurrentHz`，
			// 非 GCU 机型上恒为 0/-1 ⇒ 这一步会被判成"假失败"。
			int hzNow = ScreenNative.GetRefreshRate(ScreenNative.FindLaptopScreen(log: false));
			return (hzNow > 0) ? new bool?(Math.Abs(hzNow - step.Number) <= 2) : ((bool?)null);
		}
		// (a)(b)（2026-10-09，实测现象「OK 按你说的」）：驱动/NVAPI 回读滞后可达 2~4 秒 ——
		// 此刻"对不上"**不再判「设下去了，但读回来对不上」（那是 GPU 假失败）**，改回 null（= 已下发·待确认 Sent）；
		// 多拍重读（300ms/2s/4s + 每次 GCU 状态刷新）由 PerfLazyVerifier 在后台跑，读到一致自动升级为已确认。
		case PerfApplyVerify.GpuClockOffset:
			if (!_hw.DirectGpuOverclockBackendPresent)
			{
				return null;
			}
			if (step.Kind == PerfApplyStepKind.ApplyGpuOverclock)
			{
				bool matchOffsets = _hw.DriverGpuOverclockFieldMatches("GpuCoreClockOffsetOC", step.GpuOffsets?.Core ?? 0) && _hw.DriverGpuOverclockFieldMatches("GpuMemoryClockOffsetOC", step.GpuOffsets?.Memory ?? 0);
				return matchOffsets ? new bool?(true) : ((bool?)null);
			}
			bool matchField = _hw.DriverGpuOverclockFieldMatches(step.WireKey, step.Number);
			return matchField ? new bool?(true) : ((bool?)null);
		case PerfApplyVerify.CpuPackagePower:
			// 无界 / 星耀 APU：功耗墙走本机 SMU，回读只作诊断、不参与判定（同本机 SMU 应用判据）。
			// 否则 GCU 模式下每次开机重放都被判「设下去了，但读回来对不上」⇒ 整单"未切换成功"、
			// 风扇曲线存档被回滚，看起来就是"GCU 模式没有重放"。
			if (_hw.SmuCustomApu)
			{
				Logger.WriteLine("[perfmode] 本机 SMU 功耗墙回读仅诊断（"
					+ (step.WireKey ?? step.Kind.ToString()) + "=" + step.Number + "）⇒ 记已下发");
				return null;
			}
			return VerifyCpuPowerLimit(step.Number);
		case PerfApplyVerify.GpuPowerLimit:
		case PerfApplyVerify.FanDuty:
			return null;
		default:
			return null;
		}
	}

	private async Task<bool?> VerifyModeAsync(PerfApplyStep step, CancellationToken ct)
	{
		if (step.Kind == PerfApplyStepKind.SwitchFirmwareSlot)
		{
			return await _hw.WaitForStateAsync(() => _hw.OperatingMode == 3 && _hw.CustomProfileIndex == step.Number, TimeSpan.FromMilliseconds(1200L), ct).ConfigureAwait(continueOnCapturedContext: false) || (_hw.OperatingMode == 3 && _hw.CustomProfileIndex == step.Number);
		}
		// 声明 noVisualSync=1 的机型：EC 视觉档回读不出真实档位（恒为 0），
		// 拿它做验收会在每次切换等 1.2 秒后必然判"读回来对不上"⇒ 整单未切换成功、界面不高亮。
		// ⇒ 这类机型写入成功即视为已下发（未确认），不拿回读判失败。
		if (MechrevoLite.Hardware.DeclarationRuntime.Flag("modeSpy", "noVisualSync"))
		{
			Logger.WriteLine("[perfmode] 档位验收：本机声明视觉档不可读 ⇒ 写入即视为已下发（不回读判失败）");
			return null;
		}
		// EC 直连：档位回读走本地 EC（GCU 不在时 OperatingMode 读不到，用它会假失败）。
		if (_hw != null && MechrevoLite.Hardware.GcuEcMode.IsEcMode && !_hw.IsGcuConnected)
		{
			int expectedVisual = PerfModeMapping.ToServiceMode((PerfModeKind)step.Number);
			long deadline = Environment.TickCount64 + 1200;
			while (true)
			{
				if (MechrevoLite.Hardware.GcuEcExperimental.TryReadVisualMode(out int ecVisual)
					&& ecVisual == expectedVisual)
				{
					return true;
				}
				if (Environment.TickCount64 >= deadline || ct.IsCancellationRequested)
				{
					return false;
				}
				await Task.Delay(120, ct).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		int expected = PerfModeMapping.ToFirmwareOperatingMode((PerfModeKind)step.Number);
		return await _hw.WaitForStateAsync(() => _hw.OperatingMode == expected, TimeSpan.FromMilliseconds(1200L), ct).ConfigureAwait(continueOnCapturedContext: false) || _hw.OperatingMode == expected;
	}

	internal static bool? VerifyCpuPowerLimit(int watts)
	{
		return EvaluateCpuPowerLimit(watts, HardwareControl.cpuPower);
	}

	internal static bool? EvaluateCpuPowerLimit(int watts, float? measured)
	{
		if (watts > 0 && measured.HasValue)
		{
			float valueOrDefault = measured.GetValueOrDefault();
			if (!(valueOrDefault <= 0f))
			{
				double num = (double)watts * 1.15 + 5.0;
				if ((double)valueOrDefault > num)
				{
					return false;
				}
				if ((double)valueOrDefault >= (double)watts * 0.85)
				{
					return true;
				}
				return null;
			}
		}
		return null;
	}
}
