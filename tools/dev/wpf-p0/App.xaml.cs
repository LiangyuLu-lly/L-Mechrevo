using System;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading.Tasks;

namespace L_Mechrevo.WpfP0;

public partial class App : Application
{
    static App()
    {
        System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += ResolveLanguageSatellite;
    }

    private static System.Reflection.Assembly? ResolveLanguageSatellite(
        System.Runtime.Loader.AssemblyLoadContext context, System.Reflection.AssemblyName name)
    {
        if (string.IsNullOrWhiteSpace(name.Name)
            || !name.Name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(name.CultureName))
        {
            return null;
        }
        try
        {
            string culture = CultureInfo.GetCultureInfo(name.CultureName).Name;
            string path = Path.Combine(AppContext.BaseDirectory, "Language", culture, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>每个下拉框装载时挂一次展开事件（只挂一次，重复装载不会叠加）。</summary>
    private static void ComboLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox combo)
        {
            return;
        }
        combo.DropDownOpened -= ComboDropDownOpened;
        combo.DropDownOpened += ComboDropDownOpened;
    }

    /// <summary>列表展开：给 Popup 内容挂滚轮处理，鼠标停在列表上就能滚动。</summary>
    private static void ComboDropDownOpened(object? sender, EventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox combo)
        {
            return;
        }
        if (combo.Template?.FindName("PART_Popup", combo) is not System.Windows.Controls.Primitives.Popup { Child: { } child })
        {
            return;
        }
        child.PreviewMouseWheel -= PopupPreviewMouseWheel;
        child.PreviewMouseWheel += PopupPreviewMouseWheel;
    }

    /// <summary>列表滚轮：一格 120px（与页面滚动同一档）；到底或没有可滚高度时交回默认处理，不吞事件。</summary>
    private static void PopupPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject root)
        {
            return;
        }
        System.Windows.Controls.ScrollViewer? scroll = FindInTree<System.Windows.Controls.ScrollViewer>(root);
        if (scroll == null || scroll.ScrollableHeight <= 0)
        {
            return;
        }
        double target = scroll.VerticalOffset - e.Delta;
        if (target < 0 || target > scroll.ScrollableHeight)
        {
            return;
        }
        scroll.ScrollToVerticalOffset(target);
        e.Handled = true;
    }

    private static T? FindInTree<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T hit)
        {
            return hit;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            T? found = FindInTree<T>(VisualTreeHelper.GetChild(root, i));
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    private static readonly string InstanceMutexName =
        Environment.GetEnvironmentVariable("L_MECHREVO_WPF_INSTANCE") is { Length: > 0 } customInstance
            ? @"Local\" + customInstance
            : @"Local\L-Mechrevo";
    private static readonly string ShowMainEventName = InstanceMutexName + ".ShowMain";
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private EventWaitHandle? _showMainEvent;
    private RegisteredWaitHandle? _showMainWait;

    private bool _intelVoltagePreview;

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length == 1 && string.Equals(e.Args[0], "--preview-intel-voltage", StringComparison.OrdinalIgnoreCase))
        {
            _intelVoltagePreview = true;
            Thread.CurrentThread.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            var preview = new CpuTuningWindow(intelPreview: true)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            MainWindow = preview;
            preview.Show();
            return;
        }
        InstallCrashHandlers();
        // 更新进程等主程序退出后再替换文件。此分支不启动界面或后端。
        if (L_Mechrevo.WpfP0.Services.DllUpdateHelper.IsInvocation(e.Args))
        {
            string[] args = e.Args;
            int exitCode = await System.Threading.Tasks.Task.Run(() => L_Mechrevo.WpfP0.Services.DllUpdateHelper.RunAsync(args));
            Shutdown(exitCode);
            return;
        }
        // 下拉列表展开时，列表内容在独立 Popup 里，不经过 ComboBox 的视觉树，
        // 所以在展开事件上给 Popup 内容挂一次滚轮处理，鼠标停在列表上即可滚动。
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ComboBox),
            FrameworkElement.LoadedEvent, new RoutedEventHandler(ComboLoaded), true);
        // GCU 预热窗口：首次安装本程序 / 首次装载 GCU / 从 EC 切回 GCU 后 5 分钟内，
        // GCU 未就绪属正常，不作为故障上报。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.IsTongfangFamily)
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.BeginGcuWarmupOnStartup();
        }
        // 官方控制台对齐放在最前面：EC 模式下如果官方 GCU 还开着（界面/服务），先关掉，
        // 避免它和本地 EC 抢档位/按键；GCU 模式下只关界面（开了隔离时）。
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                if (!L_Mechrevo.WpfP0.Services.WpfBackend.IsTongfangFamily) return;
                if (L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive)
                {
                    // 开机就是 EC 模式：挂上"GCU 又起来了就再停一次"的守护（GCU 是手动服务，会被按需拉起）。
                    L_Mechrevo.WpfP0.Services.WpfBackend.EcMarkActive();
                    (bool ok, string detail) = MechrevoLite.Helpers.OfficialConsoleIsolation.EnsureEcModeIsolation();
                    Logger.WriteLine("[official-console] 启动对齐(EC) ⇒ " + (ok ? "完成" : "未完全生效") + " · " + detail);
                }
                else
                {
                    (bool _, string detail) = MechrevoLite.Helpers.OfficialConsoleIsolation.EnsureGcuModeUiIsolation();
                    Logger.WriteLine("[official-console] 启动对齐(GCU) ⇒ " + detail);
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[official-console] 启动对齐异常：" + ex.Message);
            }
        });
        // ACPIDriver 自愈：装机目录里带着驱动文件、但系统里设备打不开时，后台装一次（EC 通道全靠它）。
        // 放后台线程执行，安装/等待设备就绪不会卡启动；失败只写日志。
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                L_Mechrevo.WpfP0.Services.WpfBackend.EnsureAcpiDriverInBackground();
            }
            catch (Exception ex)
            {
                Logger.WriteError("[acpi-drv] 自愈异常（已吞掉）：" + ex.GetType().Name + " " + ex.Message);
            }
        });
        // 空闲时预热一次摄像头设备探测（只读枚举），避免首次打开开关列表才现探测。
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                bool hasCamera = L_Mechrevo.WpfP0.Services.WpfBackend.WarmupCameraProbe();
                Logger.WriteLine("[camera] 设备探测预热：" + (hasCamera ? "有摄像头" : "未发现摄像头"));
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[camera] 探测预热失败（已吞掉）：" + ex.GetType().Name + " " + ex.Message);
            }
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // ⭐ task-24：`--ui-probe` 优先无界面处理（等价旧 Program.cs:340-343：必须在单实例互斥体之前，
        //   预览/帮助不建主窗、不连硬件。list=退出 0；未知能力档/窗体=退出 2；正常启动不受影响）。
        if (L_Mechrevo.WpfP0.Services.UiProbeRunnerService.TryHandleHeadless(e.Args, out int uiProbeExitCode))
        {
            Environment.ExitCode = uiProbeExitCode;
            Shutdown();
            return;
        }
        // task-40：JIGUANG 机型已知 NVML 原生 AV（0xc0000005），在采样泵启动前先停用进程内 NVML。
        L_Mechrevo.WpfP0.Services.NvmlSafetyPolicy.Apply();

        bool startupLaunch = false;
        foreach (string arg in e.Args)
        {
            if (string.Equals(arg, "startup", StringComparison.OrdinalIgnoreCase))
            {
                startupLaunch = true;
                break;
            }
        }
        // ⭐ task-22：兼容旧 Program.Main 的无界面启动参数（charge / --register-autostart）。
        //   必须在单实例互斥体之前处理：计划任务/提权注册不应被已有 UI 实例挡掉。
        if (L_Mechrevo.WpfP0.Services.HeadlessStartupService.TryHandle(e.Args, out int headlessExitCode))
        {
            Environment.ExitCode = headlessExitCode;
            Shutdown();
            return;
        }
        _instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out bool createdNew);
        _ownsInstanceMutex = createdNew;
        if (!createdNew)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowMainEventName, out EventWaitHandle? existing))
                {
                    existing.Set();
                    existing.Dispose();
                }
            }
            catch
            {
            }
            Shutdown();
            return;
        }
        _showMainEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowMainEventName);
        _showMainWait = ThreadPool.RegisterWaitForSingleObject(
            _showMainEvent,
            (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (MainWindow is OriginalStyleWindow owner)
                {
                    owner.ShowMainFromExternal();
                }
                else if (MainWindow is Window window)
                {
                    window.Show();
                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = WindowState.Normal;
                    }
                    window.Activate();
                }
            }),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
        try
        {
            string language = MechrevoLite.AppConfig.GetString("language") ?? "zh-CN";
            CultureInfo uiCulture = CultureInfo.GetCultureInfo(
                language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? "en-US" : "zh-CN");
            Thread.CurrentThread.CurrentUICulture = uiCulture;
            CultureInfo.DefaultThreadCurrentUICulture = uiCulture;
        }
        catch
        {
        }
        // ⭐ task-24：启动诊断日志（等价旧 Program.cs:920-954 顺序：UiQa/Force30Perf/LightCompat/KeyboardCtrl*/
        //   MachineCodeProbe；全部只读，子项内部各自 try/catch，失败绝不影响启动）。
        //   单实例判定之后调用 ⇒ 第二个实例不会再重复打一遍（旧 Program 的同一时序语义）。
        try
        {
            L_Mechrevo.WpfP0.Services.StartupDiagnosticsService.Run();
            // ModelScope：基线 MigrateToModelScope 全库 0 调用（task-20 核对）⇒ 这里只补只读 marker 日志，不迁移。
            L_Mechrevo.WpfP0.Services.ModelScopeDiagnosticsService.LogStatus();
            // UiQa：初始化/缓存开关 + 启动状态行（默认 OFF 也打），只影响显隐（窗口钩子后续任务做）。
            _ = L_Mechrevo.WpfP0.Services.UiQaShowAll.Enabled;
            L_Mechrevo.WpfP0.Services.UiQaShowAll.LogStartupState();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[diag] 启动诊断接线失败（不影响启动）：" + ex.GetType().Name + " " + ex.Message);
        }
        // ⭐ task-24：合法 `--ui-probe <profile>:<form>` 时应用合成能力位预览（旧 UiProbeRunner 语义；无参数时无操作）。
        L_Mechrevo.WpfP0.Services.UiProbeRunnerService.TryApplyPreview(e.Args);
        // ⭐ task-24：息屏生命周期（等价旧 Program.cs:979 / SettingsForm PBT_APMSUSPEND、APMRESUMEAUTOMATIC）：
        //   启动后台清 usbmmidd 虚拟屏残留 + 挂电源事件；退出恢复在 OnExit（不阻塞启动）。
        L_Mechrevo.WpfP0.Services.VirtualDisplayBlankService.InitializeStartupCleanup();
        L_Mechrevo.WpfP0.Services.VirtualDisplayBlankService.AttachPowerEvents();
        // 后端控制组件的就绪分解：服务键在但载荷缺失时，写失败要给可执行的提示，而不是让人反复点。
        // 门控的本地通道证据：后端声明 Unknown 时，本地 HID/EC 通道可用即视为支持。
        L_Mechrevo.WpfP0.Services.WpfBackend.AttachLocalChannelEvidence();
        MechrevoLite.Mode.PerfModeRunner.RejectedDetailProvider = () =>
            L_Mechrevo.WpfP0.Services.WpfBackend.GcuPayloadMissing
                ? "未安装或缺少控制组件（载荷缺失），请重装控制组件后再试"
                : null;
        try
        {
            if (L_Mechrevo.WpfP0.Services.WpfBackend.IsTongfangFamily)
            {
                Logger.WriteError("[gcu-ready] 载荷=" + (L_Mechrevo.WpfP0.Services.WpfBackend.GcuPayloadMissing ? "缺失" : "存在")
                    + " · " + L_Mechrevo.WpfP0.Services.WpfBackend.GcuPayloadDetail
                    + " · 控制端口 13688=" + (L_Mechrevo.WpfP0.Services.WpfBackend.GcuControlPortReachable ? "通" : "不通"));
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[gcu-ready] 就绪判定失败：" + ex.Message);
        }

        ApplyFont();
        // ⭐ task-22：与旧 Program 一致，后台核对/修复启动计划任务（失败只记日志，不阻塞 UI）✅
        _ = System.Threading.Tasks.Task.Run(() => global::Startup.StartupCheck());
        MechrevoLite.Hardware.ModelRegistryServer.RefreshInBackground();
        _ = Task.Run(() => MechrevoLite.HardwareControl.EnableLocalMonitoring());
        base.OnStartup(e);
        // 系统 CapsLock / NumLock 变化时弹 LM OSD，并让快捷开关跟随真实状态。
        if (!string.Equals(Environment.GetEnvironmentVariable("LMECHREVO_DISABLE_LOCK_OSD"), "1", StringComparison.Ordinal))
        {
            LockKeyOsdService.Start();
        }
        // 暂不补充九键映射：Fn+SCRLK 只显示 ScrollLock OSD，不改键码。
        // Wi-Fi / 蓝牙：和 OpenRevo 一样用 Windows Radio 状态轮询，
        // 系统里切换也能同步 OSD / 开关状态；只读探测，不改变硬件策略。
        if (!string.Equals(Environment.GetEnvironmentVariable("LMECHREVO_DISABLE_RADIO"), "1", StringComparison.Ordinal))
        {
            MechrevoLite.Helpers.RadioSwitch.Start();
        }
        OriginalStyleWindow window = new();
        MainWindow = window;
        // 主窗口"创建但不可见"的两种情形：宽屏模式（界面在宽屏窗口里）和自启动驻留。
        // 两种都离屏 + 全透明创建，避免自启动时窗口先在右下角画出来再被隐藏。
        bool hiddenCreate = startupLaunch
            || string.Equals(MechrevoLite.AppConfig.GetString("last_window_mode"), "wide", StringComparison.OrdinalIgnoreCase);
        if (hiddenCreate)
        {
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
        }
        else
        {
            window.PositionCompactBottomRight();
        }
        window.Show();
        // ⭐ task-23：后端连接后的 P0 启动恢复（限充核对/风扇启动清理/CPU 自动应用/无界曲线）
        L_Mechrevo.WpfP0.Services.StartupRecoveryService.Schedule();
        if (startupLaunch)
        {
            // ⭐ task-23：旧 startMinimized 语义——启动任务仅驻留托盘，不显示主界面。
            // 在 SystemIdle 执行，确保 OriginalStyleWindow 的 wide 页也已按 last_window_mode 打开后再隐藏。
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    foreach (Window openWindow in Application.Current.Windows)
                    {
                        // 启动任务静默驻留只隐藏主窗口；悬浮窗如果上次是打开的，
                        // 必须保留，否则 Hide 会触发 IsVisibleChanged 把状态改成 0。
                        if (openWindow is L_Mechrevo.WpfP0.OverlayWindow)
                        {
                            continue;
                        }
                        openWindow.ShowInTaskbar = false;
                        openWindow.Hide();
                    }
                    // 离屏 + 透明的创建属性只服务于启动这一次；隐藏后还原透明度，
                    // 之后从托盘或外部唤起都走 ShowCompactWindow，不会再带着隐藏属性显示。
                    window.Opacity = 1;
                    Logger.WriteLine("[startup] startup 参数：已静默驻留托盘（启动恢复继续后台执行）");
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("[startup] 静默驻留失败（已吞掉）：" + ex.GetType().Name + " " + ex.Message);
                }
            }), System.Windows.Threading.DispatcherPriority.SystemIdle);
        }
    }

    /// <summary>兜底记录隐藏窗口/后台线程异常，避免只弹“应用程序错误”而没有堆栈。</summary>
    private void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrash("AppDomain", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrash("Task", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrash("Dispatcher", args.Exception);
            // UI 线程的单个命令/刷新异常不再弹系统“应用程序错误”对话框；
            // 已写完整堆栈，方便下次直接定位。
            args.Handled = true;
            try
            {
                ToastService.Show("内部错误已记录，详情见 crash.txt", failure: true);
            }
            catch
            {
            }
        };
    }

    /// <summary>同一崩溃签名的最近一次完整记录时间（去重窗口用）。</summary>
    private static readonly System.Collections.Generic.Dictionary<string, (DateTime Last, int Suppressed)> CrashSignatures = new();

    private static readonly object CrashLock = new();

    private static void WriteCrash(string source, Exception? ex)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MechrevoLite");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "crash.txt");
            string firstFrame = L_Mechrevo.WpfP0.Services.WpfBackend.CrashFirstFrame(ex?.StackTrace);
            string signature = L_Mechrevo.WpfP0.Services.WpfBackend.CrashSignature(source, ex?.GetType().FullName ?? "", firstFrame);
            DateTime nowUtc = DateTime.UtcNow;
            string text;
            lock (CrashLock)
            {
                CrashSignatures.TryGetValue(signature, out (DateTime Last, int Suppressed) state);
                if (!L_Mechrevo.WpfP0.Services.WpfBackend.CrashShouldWriteFull(nowUtc, state.Last))
                {
                    // 窗口期内重复：只累计次数，不写堆栈（避免同一异常刷满 crash.txt）。
                    CrashSignatures[signature] = (state.Last, state.Suppressed + 1);
                    return;
                }
                string suppressed = state.Suppressed > 0 ? "（上次之后同类已抑制 " + state.Suppressed + " 次）" : "";
                CrashSignatures[signature] = (nowUtc, 0);
                text = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] "
                    + source + " · " + (ex == null ? "(no exception object)" : ex.ToString())
                    + suppressed + Environment.NewLine + new string('-', 72) + Environment.NewLine;
            }
            FileInfo info = new(path);
            if (info.Exists && L_Mechrevo.WpfP0.Services.WpfBackend.CrashShouldRotate(info.Length))
            {
                File.Move(path, path + ".1", overwrite: true);
            }
            File.AppendAllText(path, text, System.Text.Encoding.UTF8);
        }
        catch
        {
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        HandBackHidKeyboardToFirmware("SessionEnding/关机或重启");
        base.OnSessionEnding(e);
    }

    private static void HandBackHidKeyboardToFirmware(string reason)
    {
        try
        {
            bool ok = L_Mechrevo.WpfP0.Services.WpfBackend.rgb?.HandBackToFirmware() == true;
            Logger.WriteLine("[hid-fx] 生命周期交还：" + reason + " ⇒ " + (ok ? "OK" : "跳过或失败"));
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[hid-fx] 生命周期交还异常：" + reason + " · " + ex.GetType().Name);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_intelVoltagePreview)
        {
            base.OnExit(e);
            return;
        }
        // 用户退出应用时最后再交还 HID 键盘；与 SessionEnding 共用幂等收尾。
        HandBackHidKeyboardToFirmware("App.OnExit");
        // Logo 灯平时只写内存，这里用保存位写回固件，退出后不会回落到单色。
        try
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.HandBackLogoToFirmware();
        }
        catch
        {
        }
        // ⭐ task-24：退出恢复显示 + 解挂电源事件（等价旧 SettingsForm.DisposeRuntimeResources 的 RestoreImmediate；
        //   幂等：未息屏时内部直接返回，不改变用户可见行为）。
        try
        {
            L_Mechrevo.WpfP0.Services.VirtualDisplayBlankService.Shutdown();
        }
        catch
        {
        }
        try
        {
            MechrevoLite.HardwareControl.DisableLocalMonitoring();
        }
        catch
        {
        }
        // 自定义风扇接管退出：无界停止写 EC；宝龙达停曲线并交回固件。
        try
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.StopWujieFanActive("程序退出");
        }
        catch
        {
        }
        try
        {
            // 宝龙达：停用曲线并交回固件（内部按机型判定，非宝龙达直接跳过）。
            L_Mechrevo.WpfP0.Services.WpfBackend.RestoreBaolongdaFanOnExit();
        }
        catch
        {
        }
        _showMainWait?.Unregister(null);
        _showMainEvent?.Dispose();
        if (_ownsInstanceMutex)
        {
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch
            {
            }
        }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

    private static void ApplyFont()
    {
        try
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "Fonts");
            string regular = Path.Combine(dir, "HarmonyOS_Sans_SC_Regular.ttf");
            string bold = Path.Combine(dir, "HarmonyOS_Sans_SC_Bold.ttf");
            bool installed = UserFontInstaller.EnsureInstalled(regular, bold);
            FontFamily regularFamily;
            FontFamily boldFamily;
            if (installed)
            {
                regularFamily = new FontFamily("HarmonyOS Sans SC");
                boldFamily = new FontFamily("HarmonyOS Sans SC");
            }
            else
            {
                regularFamily = File.Exists(regular)
                    ? new FontFamily(regular + "#HarmonyOS Sans SC")
                    : new FontFamily("HarmonyOS Sans SC");
                boldFamily = File.Exists(bold)
                    ? new FontFamily(bold + "#HarmonyOS Sans SC")
                    : new FontFamily("HarmonyOS Sans SC");
            }
            Application.Current.Resources["AppFontFamily"] = regularFamily;
            Application.Current.Resources["AppFontBoldFamily"] = boldFamily;
        }
        catch
        {
        }
    }
}
