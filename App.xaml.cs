using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using GsvTrainer.Models;
using GsvTrainer.Services;

namespace GsvTrainer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        if (e.Args.Length > 0 && e.Args[0].StartsWith("--", StringComparison.Ordinal))
        {
            RunCommandLineMode(e.Args);
            return;
        }

        ShowMainWindow();
    }

    /// <summary>界面线程上的未处理异常：记下堆栈并告知用户，而不是静默退出。</summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var logPath = WriteCrashLog(e.Exception);
        MessageBox.Show(
            $"程序遇到未处理的错误，已经中止当前操作。\n\n{e.Exception.Message}\n\n详细堆栈：{logPath}",
            "GPT-SoVITS 角色训练流水线",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
        Shutdown();
    }

    /// <summary>非界面线程上的未处理异常：只能记日志，进程随后会结束。</summary>
    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            WriteCrashLog(exception);
        }
    }

    private static string WriteCrashLog(Exception exception)
    {
        var path = Path.Combine(SettingsStore.StateDirectory, "crash.log");
        var report = new StringBuilder()
            .Append("时间：").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n')
            .Append("版本：").Append(typeof(App).Assembly.GetName().Version).Append('\n')
            .Append(exception).Append('\n')
            .ToString();

        try
        {
            Directory.CreateDirectory(SettingsStore.StateDirectory);
            File.AppendAllText(path, report, new UTF8Encoding(false));
        }
        catch (IOException)
        {
            // 连日志都写不下去时不再抛出，避免掩盖原始异常。
        }
        catch (UnauthorizedAccessException)
        {
        }

        return path;
    }

    /// <summary>处理 <c>--selftest</c>、<c>--smoke</c>、<c>--smoke-all</c>、<c>--screenshot</c> 等命令行模式。</summary>
    /// <param name="args">命令行参数。</param>
    private void RunCommandLineMode(string[] args)
    {
        var mode = args[0].ToLowerInvariant();

        // 路径里可能带空格。Start-Process 的 ArgumentList 数组不会自动加引号，
        // 于是路径会被拆成多个参数，这里重新拼回一整条。
        var target = args.Length > 1
            ? string.Join(' ', args[1..])
            : Path.Combine(Path.GetTempPath(), "gsvtrainer-report.txt");

        if (mode is "--screenshot" or "--screenshot-dropdown" or "--screenshot-locked" or "--screenshot-hint")
        {
            StartScreenshotMode(
                target,
                captureDropDown: mode == "--screenshot-dropdown",
                locked: mode == "--screenshot-locked",
                hint: mode == "--screenshot-hint");
            return;
        }

        if (mode == "--screenshot-import")
        {
            StartImportScreenshot(target);
            return;
        }

        if (mode == "--screenshot-conflict")
        {
            StartConflictScreenshot(target);
            return;
        }

        if (mode == "--screenshot-tooltip")
        {
            StartTooltipScreenshot(target);
            return;
        }

        if (mode == "--screenshot-setup")
        {
            StartSetupScreenshot(target);
            return;
        }

        var text = mode switch
        {
            "--asr" => SmokeTest
                .RunAsrOnlyAsync(target, Path.Combine(Path.GetTempPath(), "gsvtrainer-asr-report.txt"))
                .GetAwaiter().GetResult(),
            "--archive" => SmokeTest
                .RunArchiveProbeAsync(target, Path.Combine(Path.GetTempPath(), "gsvtrainer-archive-report.txt"))
                .GetAwaiter().GetResult(),
            "--smoke" => SmokeTest.RunAsync(target, includeTraining: false).GetAwaiter().GetResult(),
            "--smoke-all" => SmokeTest.RunAsync(target, includeTraining: true).GetAwaiter().GetResult(),
            _ => SelfTest.RunAsync(target).GetAwaiter().GetResult(),
        };

        Console.WriteLine(text);
        Shutdown();
    }

    /// <summary>把主界面摆到屏幕外渲染成 PNG，等显卡探测完成后自动截图并退出。</summary>
    /// <param name="target">PNG 输出路径。</param>
    /// <param name="captureDropDown">是否额外展开下拉框，并各自渲染成单独的 PNG。</param>
    /// <param name="locked">是否先切到「队列执行中」的参数锁定状态。</param>
    /// <param name="hint">是否显示「已应用到选中任务」的提示。</param>
    private void StartScreenshotMode(string target, bool captureDropDown, bool locked, bool hint = false)
    {
        var install = GsvLocator.Locate();
        if (install is null)
        {
            Shutdown();
            return;
        }

        var preview = new MainWindow(install)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };

        preview.Show();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(32) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();

            if (locked)
            {
                preview.ApplyLockedStateForCapture();
            }

            // 灌一些日志，好让滚动条出现在渲染结果里，便于核对样式。
            preview.FillLogForCapture(60);
            preview.SelectFirstTaskForCapture();
            if (hint)
            {
                preview.ShowApplyHintForCapture();
            }

            if (!captureDropDown)
            {
                UiSnapshot.Capture(preview, target);
                CaptureEveryTab(preview, target);
                Shutdown();
                return;
            }

            var popups = preview.OpenDropDownsForCapture();

            // Popup 要等一次布局才量得出尺寸，下一拍再渲染。
            var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            settle.Tick += (_, _) =>
            {
                settle.Stop();
                var directory = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
                var name = Path.GetFileNameWithoutExtension(target);

                // 先把弹窗抓下来：切标签页会让它们失活，渲染出来就是空白。
                foreach (var (popupName, element) in popups)
                {
                    UiSnapshot.CaptureElement(element, Path.Combine(directory, $"{name}.{popupName}.png"), preview);
                }

                UiSnapshot.Capture(preview, target);
                CaptureEveryTab(preview, target);
                Shutdown();
            };
            settle.Start();
        };
        timer.Start();
    }

    /// <summary>把导入模型窗口离屏渲染成 PNG。</summary>
    /// <param name="target">PNG 输出路径。</param>
    private void StartImportScreenshot(string target)
    {
        var install = GsvLocator.Locate();
        if (install is null)
        {
            Shutdown();
            return;
        }

        var preview = new ImportModelWindow(install)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };

        preview.Show();
        preview.PopulateCandidatesForCapture();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            UiSnapshot.Capture(preview, target);
            Shutdown();
        };
        timer.Start();
    }

    /// <summary>用真实的实验目录构造一份冲突快照，把冲突窗口离屏渲染成 PNG。</summary>
    /// <param name="target">PNG 输出路径。</param>
    private void StartConflictScreenshot(string target)
    {
        var install = GsvLocator.Locate();
        if (install is null)
        {
            Shutdown();
            return;
        }

        var existing = Directory.Exists(install.ExpRoot)
            ? Directory.EnumerateDirectories(install.ExpRoot)
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .OrderByDescending(name => Directory.GetLastWriteTime(Path.Combine(install.ExpRoot, name!)))
                .FirstOrDefault()
            : null;

        if (existing is null)
        {
            Shutdown();
            return;
        }

        var settings = new PipelineSettings();
        var snapshot = ExperimentProbe.Inspect(install, settings, existing, install.Root);

        var preview = new ExperimentConflictWindow(snapshot, settings.RecentExperimentDays)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };

        preview.Show();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            UiSnapshot.Capture(preview, target);
            Shutdown();
        };
        timer.Start();
    }

    /// <summary>把「没找到 GPT-SoVITS」的定位窗口渲染成三张图：扫描中、扫到候选、一个都没扫到。</summary>
    /// <param name="target">主输出路径，另外两张图据它派生文件名。</param>
    private void StartSetupScreenshot(string target)
    {
        var preview = new SetupWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            ShowInTaskbar = false,
        };

        // 这里用 Show 而不是 ShowDialog：截图模式跑在启动流程里，没有可阻塞的模态循环。
        preview.Show();

        var directory = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
        var name = Path.GetFileNameWithoutExtension(target);

        // 扫描在 Loaded 里就启动了，而且可能几百毫秒就跑完。
        // 想抓到「正在扫描」这一屏，只能在 Show 之后立刻渲染，不能等定时器。
        preview.UpdateLayout();
        UiSnapshot.Capture(preview, Path.Combine(directory, $"{name}.scanning.png"));

        WaitForScanThenCapture(preview, directory, name, target);
    }

    private void WaitForScanThenCapture(SetupWindow preview, string directory, string name, string target)
    {
        var deadline = DateTime.Now.AddSeconds(90);

        var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        poll.Tick += (_, _) =>
        {
            var done = preview.ScanCompletion is { IsCompleted: true };
            if (!done && DateTime.Now < deadline)
            {
                return;
            }

            poll.Stop();

            // 磁盘上真实扫出来的结果
            UiSnapshot.Capture(preview, Path.Combine(directory, $"{name}.found.png"));
            _ = target;

            // 再把界面切成「一个候选都没扫到」的样子，这是目标机器上没有 GPT-SoVITS 时看到的那一屏
            preview.ApplyEmptyResultForCapture();
            preview.UpdateLayout();
            UiSnapshot.Capture(preview, Path.Combine(directory, $"{name}.empty.png"));

            Shutdown();
        };
        poll.Start();
    }

    /// <summary>把一条提示气泡离屏渲染成 PNG，用来核对气泡配色。</summary>
    /// <param name="target">PNG 输出路径。</param>
    /// <remarks>气泡渲染在独立的 Popup 窗口里，必须单独取出来渲染。</remarks>
    private void StartTooltipScreenshot(string target)
    {
        var host = new Window
        {
            Width = 320,
            Height = 160,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Background = System.Windows.Media.Brushes.Transparent,
        };

        host.Show();

        var tip = new System.Windows.Controls.ToolTip
        {
            PlacementTarget = host,
            Content = "启动 GPT-SoVITS 自带的 WebUI。不要与训练队列同时跑，两者都会用到 TEMP 目录。",
            IsOpen = true,
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            tip.UpdateLayout();
            UiSnapshot.CaptureElement(tip, target, host);
            tip.IsOpen = false;
            host.Close();
            Shutdown();
        };
        timer.Start();
    }

    /// <summary>把参数标签页逐页渲染出来，便于一次核对所有面板的排版。</summary>
    /// <param name="window">主界面。</param>
    /// <param name="target">主输出路径，派生文件名据此生成。</param>
    private static void CaptureEveryTab(MainWindow window, string target)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(target)) ?? ".";
        var name = Path.GetFileNameWithoutExtension(target);
        var tabCount = window.SelectTabForCapture(0);

        for (var index = 0; index < tabCount; index++)
        {
            window.SelectTabForCapture(index);
            if (window.Content is not FrameworkElement root)
            {
                continue;
            }

            UiSnapshot.CaptureElement(root, Path.Combine(directory, $"{name}.tab{index}.png"), window);
        }

        window.SelectTabForCapture(0);
    }

    /// <summary>正常启动：先定位安装目录，再开主界面。</summary>
    private void ShowMainWindow()
    {
        var install = GsvLocator.Locate();
        if (install is null)
        {
            var setup = new SetupWindow();
            if (setup.ShowDialog() != true || setup.Selected is null)
            {
                Shutdown();
                return;
            }

            install = setup.Selected;
        }

        var window = new MainWindow(install);

        // SetupWindow 是第一个被创建的窗口，必须显式把主窗口指回 MainWindow，
        // 否则 ShutdownMode 会认错对象，关掉主界面后进程不会退出。
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }
}
