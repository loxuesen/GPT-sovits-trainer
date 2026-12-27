using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GsvTrainer.Models;
using GsvTrainer.Services;
using Microsoft.Win32;

namespace GsvTrainer;

/// <summary>主界面：参数面板、任务队列与运行日志。</summary>
public partial class MainWindow : Window
{
    /// <summary>ASR 后端候选；<c>Value</c> 是 <c>tools/asr/config.py</c> 里 <c>asr_dict</c> 的键。</summary>
    private static readonly ChoiceOption[] AsrModelChoices =
    [
        new("Faster Whisper (多语种)", "Faster Whisper（多语种，推荐）"),
        new("达摩 ASR (中文)", "达摩 ASR（中文 / 粤语）"),
    ];

    /// <summary>每种 ASR 后端支持的尺寸、语言与精度；显示文本用中文，取值仍是脚本参数原值。</summary>
    private static readonly Dictionary<string, AsrModelSpec> AsrModels = new(StringComparer.Ordinal)
    {
        ["Faster Whisper (多语种)"] = new(
            [
                new("medium", "medium（中等）"),
                new("medium.en", "medium.en（仅英文）"),
                new("large-v2", "large-v2（大）"),
                new("large-v3", "large-v3（最大，最慢）"),
                new("large-v3-turbo", "large-v3-turbo（推荐，快且准）"),
            ],
            [
                new("auto", "自动识别"),
                new("zh", "中文"),
                new("yue", "粤语"),
                new("en", "英文"),
                new("ja", "日文"),
                new("ko", "韩文"),
            ],
            [
                new("int8", "int8（最快，省显存）"),
                new("float16", "float16（平衡）"),
                new("float32", "float32（最准）"),
            ]),
        ["达摩 ASR (中文)"] = new(
            [new("large", "large")],
            [new("zh", "中文"), new("yue", "粤语")],
            [new("float32", "float32（最准）")]),
    };

    private readonly GsvInstallation _install;
    private readonly AppState _state;
    private readonly PipelineSettings _settings;
    private readonly ObservableCollection<TrainingTask> _queue;
    private readonly QueueRunner _runner = new();
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _applyHintTimer;

    private GpuProbeResult _gpu = GpuProbeResult.Unavailable(null);
    private bool _initializing = true;

    /// <summary>创建主界面。</summary>
    /// <param name="install">已校验的 GPT-SoVITS 安装目录。</param>
    public MainWindow(GsvInstallation install)
    {
        _install = install;
        _state = SettingsStore.Load();
        _settings = _state.Settings ?? new PipelineSettings();
        _queue = new ObservableCollection<TrainingTask>(_state.Queue ?? []);

        InitializeComponent();

        // 先给 LoRA 下拉框装候选值再挂 DataContext，否则 SelectedItem 会先解析成 null 并回写源属性。
        LoraRankCombo.ItemsSource = PipelineSettings.LoraRanks;

        DataContext = _settings;
        QueueGrid.ItemsSource = _queue;
        InstallPathText.Text = install.Root;

        GsvEnvironment.EnsureLayout(install);

        VersionCombo.ItemsSource = GsvVersions.All.Select(v => v.Id).ToList();
        if (GsvVersions.All.All(v => v.Id != _settings.Version))
        {
            _settings.Version = GsvVersions.DefaultId;
        }

        VersionCombo.SelectedItem = _settings.Version;
        UpdateVersionSummary();

        AsrModelCombo.ItemsSource = AsrModelChoices;
        AsrModelCombo.SelectedValue = AsrModels.ContainsKey(_settings.AsrModel)
            ? _settings.AsrModel
            : AsrModelChoices[0].Value;
        _settings.AsrModel = (string)AsrModelCombo.SelectedValue;
        RebuildAsrOptions();
        _initializing = false;

        _runner.Output += OnRunnerOutput;
        _runner.StateChanged += () => Dispatcher.BeginInvoke(RefreshQueueSummary);
        _runner.Finished += () => Dispatcher.BeginInvoke(OnQueueFinished);

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _uiTimer.Tick += (_, _) => RefreshRunningTask();
        _uiTimer.Start();

        _applyHintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _applyHintTimer.Tick += (_, _) =>
        {
            _applyHintTimer.Stop();
            ApplyParamsHint.Visibility = Visibility.Collapsed;
        };

        Loaded += async (_, _) => await ProbeGpuAsync().ConfigureAwait(true);
        Closing += OnClosing;
    }

    // ---------------------------------------------------------------- 显卡

    private async Task ProbeGpuAsync()
    {
        GpuText.Text = "检测中…";
        GpuText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
        GpuHintText.Text = "正在调用 GPT-SoVITS 自带的 PyTorch 枚举设备，首次约需十几秒";

        var result = await GpuDetector.ProbeAsync(_install, CancellationToken.None).ConfigureAwait(true);
        _gpu = result;

        if (result.Devices.Count > 0)
        {
            GpuText.Text = string.Join("    ", result.Devices.Select(device => device.Display));
            GpuText.Foreground = (System.Windows.Media.Brush)FindResource("OkBrush");

            var source = result.FromTorch ? "GPT-SoVITS 自检" : "nvidia-smi 回退";
            var half = result.IsHalf ? "开启" : "关闭";
            GpuHintText.Text = $"已自动选中全部 {result.Devices.Count} 张独立显卡（核显不会被选用）　来源：{source}　半精度：{half}";
            _settings.GpuNumbers = result.GpuNumbers;
        }
        else
        {
            GpuText.Text = "未检测到可用独立显卡";
            GpuText.Foreground = (System.Windows.Media.Brush)FindResource("FailBrush");
            GpuHintText.Text = result.Error ?? "训练将退回 CPU，速度极慢。";
            _settings.GpuNumbers = string.Empty;
        }

        _settings.ApplyHardwareDefaultsIfNeeded(_state, result);
        Persist();

        StatusText.Text = result.Devices.Count > 0
            ? $"已按 {string.Join("、", result.Devices.Select(d => $"GPU {d.Index}"))} 的显存容量填入默认批大小"
            : "未检测到独立显卡";
    }

    private async void OnReprobeGpuClick(object sender, RoutedEventArgs e) => await ProbeGpuAsync();

    // ---------------------------------------------------------------- 参数面板

    private void UpdateVersionSummary()
    {
        VersionSummaryText.Text = _settings.VersionSummary;
        GptWeightDirText.Text =
            $"GPT 权重默认保存位置（与原版 WebUI 一致）：{GsvPipeline.ResolveGptWeightDirectory(_install, GsvVersions.Get(_settings.Version))}";
    }

    /// <summary>截图调试用：展开几个下拉框，把它们的弹窗内容交出来。</summary>
    /// <returns>名称与弹窗根元素；模板尚未应用时列表为空。</returns>
    /// <remarks>Popup 渲染在独立窗口里，不属于窗口可视树，必须单独取出来才能离屏渲染。</remarks>
    internal IReadOnlyList<(string Name, FrameworkElement Element)> OpenDropDownsForCapture()
    {
        var result = new List<(string Name, FrameworkElement Element)>();
        var targets = new (string Name, ComboBox Combo)[]
        {
            ("version", VersionCombo),
            ("asrmodel", AsrModelCombo),
            ("asrsize", AsrSizeCombo),
            ("asrlang", AsrLanguageCombo),
            ("asrprec", AsrPrecisionCombo),
        };

        foreach (var (name, combo) in targets)
        {
            combo.ApplyTemplate();
            combo.IsDropDownOpen = true;

            if ((combo.Template.FindName("PART_Popup", combo) as Popup)?.Child is FrameworkElement child)
            {
                result.Add((name, child));
            }
        }

        return result;
    }

    /// <summary>截图调试用：把界面切到「队列执行中」的锁定状态。</summary>
    internal void ApplyLockedStateForCapture() => SetEditingLocked(true);

    /// <summary>截图调试用：选中队列第一行，便于核对选中态样式。</summary>
    internal void SelectFirstTaskForCapture()
    {
        if (_queue.Count > 0)
        {
            QueueGrid.SelectedIndex = 0;
        }
    }

    /// <summary>截图调试用：显示「当前设置已应用到选中任务」的提示，核对样式与排版。</summary>
    internal void ShowApplyHintForCapture()
    {
        var name = _queue.Count > 0 ? _queue[0].CharacterName : "示例角色";
        ShowApplyHint($"当前设置已应用到选中任务「{name}」");
    }

    /// <summary>截图调试用：往运行日志里灌文本，让滚动条出现在渲染结果里。</summary>
    /// <param name="lines">要写入的行数。</param>
    internal void FillLogForCapture(int lines)
    {
        for (var index = 0; index < lines; index++)
        {
            OnRunnerOutput(
                $"[样例 {index + 1:00}] INFO 这是一行用于检查滚动条样式的日志内容，"
                + "刻意写得长一些以同时触发横向滚动条。");
        }
    }

    /// <summary>截图调试用：逐页切换参数标签页。</summary>
    /// <param name="index">目标页索引。</param>
    /// <returns>标签页数量。</returns>
    internal int SelectTabForCapture(int index)
    {
        MainTabs.SelectedIndex = index;
        MainTabs.UpdateLayout();
        return MainTabs.Items.Count;
    }

    private void OnVersionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || VersionCombo.SelectedItem is not string versionId)
        {
            return;
        }

        _settings.Version = versionId;
        _settings.ResetVersionBoundPaths();
        UpdateVersionSummary();
    }

    private void OnAsrModelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AsrModelCombo.SelectedValue is not string model)
        {
            return;
        }

        _settings.AsrModel = model;
        if (!_initializing)
        {
            RebuildAsrOptions();
        }
    }

    /// <summary>按当前 ASR 后端重建尺寸、语言与精度三个下拉框，并保留仍然合法的原取值。</summary>
    private void RebuildAsrOptions()
    {
        var spec = AsrModels[_settings.AsrModel];

        AsrSizeCombo.ItemsSource = spec.Sizes;
        AsrSizeCombo.SelectedValue = KeepIfValid(spec.Sizes, _settings.AsrModelSize);
        _settings.AsrModelSize = (string)AsrSizeCombo.SelectedValue;

        AsrLanguageCombo.ItemsSource = spec.Languages;
        AsrLanguageCombo.SelectedValue = KeepIfValid(spec.Languages, _settings.AsrLanguage);
        _settings.AsrLanguage = (string)AsrLanguageCombo.SelectedValue;

        AsrPrecisionCombo.ItemsSource = spec.Precisions;
        AsrPrecisionCombo.SelectedValue = KeepIfValid(spec.Precisions, _settings.AsrPrecision);
        _settings.AsrPrecision = (string)AsrPrecisionCombo.SelectedValue;
    }

    private static string KeepIfValid(ChoiceOption[] options, string value) =>
        options.Any(option => string.Equals(option.Value, value, StringComparison.Ordinal))
            ? value
            : options[0].Value;

    private void OnAsrOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        if (AsrSizeCombo.SelectedValue is string size)
        {
            _settings.AsrModelSize = size;
        }

        if (AsrLanguageCombo.SelectedValue is string language)
        {
            _settings.AsrLanguage = language;
        }

        if (AsrPrecisionCombo.SelectedValue is string precision)
        {
            _settings.AsrPrecision = precision;
        }
    }

    // ---------------------------------------------------------------- 队列操作

    private void OnBrowseAudioClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择这个角色已切好的语音片段目录" };
        if (dialog.ShowDialog(this) == true)
        {
            AudioDirBox.Text = dialog.FolderName;
        }
    }

    private void OnAddTaskClick(object sender, RoutedEventArgs e)
    {
        var name = CharacterNameBox.Text.Trim();
        if (name.Length == 0)
        {
            Warn("请先填写角色名。角色名同时用作 logs 下的实验目录名。");
            return;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Warn($"角色名不能含有这些字符：{new string(Path.GetInvalidFileNameChars())}");
            return;
        }

        if (_queue.Any(task => string.Equals(task.CharacterName, name, StringComparison.OrdinalIgnoreCase)
                               && task.State != TaskState.Success))
        {
            Warn($"队列里已经有「{name}」了。");
            return;
        }

        var audioDir = AudioDirBox.Text.Trim().Trim('"');
        if (!Directory.Exists(audioDir))
        {
            Warn($"语音目录不存在：{audioDir}");
            return;
        }

        var snapshot = ExperimentProbe.Inspect(_install, _settings, name, audioDir);
        var action = ExistingExperimentAction.None;

        if (snapshot.Exists)
        {
            var conflict = new ExperimentConflictWindow(snapshot, _settings.RecentExperimentDays)
            {
                Owner = this,
            };

            if (conflict.ShowDialog() != true)
            {
                return;
            }

            action = conflict.Chosen;
        }

        _queue.Add(new TrainingTask
        {
            CharacterName = name,
            AudioDir = audioDir,
            Settings = _settings.Clone(),
            ExistingAction = action,
            Stage = action switch
            {
                ExistingExperimentAction.Reuse => "等待中（复用）",
                ExistingExperimentAction.Rebuild => "等待中（重建）",
                _ => "等待中",
            },
        });

        CharacterNameBox.Clear();
        Persist();
    }

    private void OnRemoveTaskClick(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not TrainingTask task)
        {
            return;
        }

        if (task.State == TaskState.Running)
        {
            Warn("这个任务正在执行，请先停止队列。");
            return;
        }

        _queue.Remove(task);
        Persist();
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e) => Move(-1);

    private void OnMoveDownClick(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int offset)
    {
        if (QueueGrid.SelectedItem is not TrainingTask task)
        {
            return;
        }

        var index = _queue.IndexOf(task);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _queue.Count)
        {
            return;
        }

        _queue.Move(index, target);
        QueueGrid.SelectedItem = task;
        Persist();
    }

    private void OnApplyParamsClick(object sender, RoutedEventArgs e)
    {
        if (QueueGrid.SelectedItem is not TrainingTask task)
        {
            Warn("请先在队列里选中一个任务。");
            return;
        }

        if (task.State == TaskState.Running)
        {
            Warn("正在执行的任务无法改参数。");
            return;
        }

        task.Settings = _settings.Clone();
        Persist();
        ShowApplyHint($"当前设置已应用到选中任务「{task.CharacterName}」");
    }

    /// <summary>显示「当前设置已应用到选中任务」的提示，几秒后自动收起。</summary>
    /// <param name="message">提示文本。</param>
    private void ShowApplyHint(string message)
    {
        ApplyParamsHintText.Text = message;
        ApplyParamsHint.Visibility = Visibility.Visible;
        _applyHintTimer.Stop();
        _applyHintTimer.Start();
    }

    // ---------------------------------------------------------------- 运行队列

    /// <summary>训练期间把参数与队列编辑控件置灰，避免改到正在执行的任务的参数。</summary>
    /// <param name="locked">是否锁定。</param>
    /// <remarks>
    /// 队列在启动时会对任务列表取快照，运行中再改参数或增删任务都不会影响本次执行，
    /// 放着可以点只会让人误以为改动生效了，所以直接锁掉。
    /// </remarks>
    private void SetEditingLocked(bool locked)
    {
        VersionPanel.IsEnabled = !locked;
        MainTabs.IsEnabled = !locked;
        QueueEditPanel.IsEnabled = !locked;
        LockBanner.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>开跑前提示「保存频率大于总轮数」的任务。</summary>
    /// <returns>用户确认继续时为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 训练脚本按 <c>(epoch + 1) % save_every == 0</c> 决定是否保存，保存频率大于总轮数时一个模型都不会存。
    /// 程序会把保存频率收到总轮数，这里先把受影响的列出来让用户知情。
    /// </remarks>
    private bool ConfirmSaveFrequency()
    {
        var risky = _queue
            .Where(task => task.State != TaskState.Success)
            .Where(task => task.Settings.SovitsSaveEveryEpoch > task.Settings.SovitsTotalEpoch
                           || task.Settings.GptSaveEveryEpoch > task.Settings.GptTotalEpoch)
            .ToList();

        if (risky.Count == 0)
        {
            return true;
        }

        var detail = string.Join(
            "\n",
            risky.Select(task =>
                $"· {task.CharacterName}：SoVITS {task.Settings.SovitsSaveEveryEpoch}/{task.Settings.SovitsTotalEpoch} 轮，"
                + $"GPT {task.Settings.GptSaveEveryEpoch}/{task.Settings.GptTotalEpoch} 轮"));

        var answer = MessageBox.Show(
            this,
            $"以下任务的保存频率大于总训练轮数，按原版逻辑训练期间不会保存任何模型：\n\n{detail}\n\n"
            + "继续将把保存频率收到总轮数，保证至少存下一个模型。要开始训练吗？",
            "保存频率大于总训练轮数",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        return answer == MessageBoxResult.OK;
    }

    private void OnStartQueueClick(object sender, RoutedEventArgs e)
    {
        if (_runner.IsRunning)
        {
            return;
        }

        if (_queue.All(task => task.State == TaskState.Success))
        {
            Warn("队列里没有待执行的任务。先填写角色名和语音目录，再点「加入队列」。");
            return;
        }

        if (!ConfirmSaveFrequency())
        {
            return;
        }

        if (!_gpu.IsGpuAvailable)
        {            var answer = MessageBox.Show(
                this,
                "没有检测到可用的独立显卡。GPT-SoVITS 在 CPU 上训练会慢到几乎不可用，确定要继续吗？",
                "没有独立显卡",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.OK)
            {
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(_settings.GpuNumbers) && _gpu.IsGpuAvailable)
        {
            _settings.GpuNumbers = _gpu.GpuNumbers;
        }

        foreach (var task in _queue.Where(t => t.State == TaskState.Running))
        {
            task.State = TaskState.Pending;
            task.Stage = "等待中";
        }

        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        SetEditingLocked(true);
        StatusText.Text = "队列已启动";

        _runner.Start(_queue.ToList(), _install, _gpu);
    }

    private void OnStopQueueClick(object sender, RoutedEventArgs e)
    {
        _runner.Stop();
        StopButton.IsEnabled = false;
        StatusText.Text = "正在停止，会连同当前子进程一起结束…";
    }

    private void OnQueueFinished()
    {
        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        SetEditingLocked(false);
        OverallProgress.Value = 0;

        var done = _queue.Count(task => task.State == TaskState.Success);
        var failed = _queue.Count(task => task.State == TaskState.Failed);
        StatusText.Text = failed == 0
            ? $"队列结束，成功 {done} 个"
            : $"队列结束，成功 {done} 个，失败 {failed} 个";

        Persist();
    }

    private void RefreshRunningTask()
    {
        var running = _queue.FirstOrDefault(task => task.State == TaskState.Running);
        if (running is null)
        {
            return;
        }

        running.RefreshDuration();
        OverallProgress.Value = running.Progress;
        StatusText.Text = $"{running.CharacterName} · {running.Stage}"
                          + (string.IsNullOrEmpty(running.Detail) ? string.Empty : $" · {running.Detail}");
    }

    private void RefreshQueueSummary()
    {
        if (!_runner.IsRunning)
        {
            return;
        }

        var pending = _queue.Count(task => task.State == TaskState.Pending);
        StatusText.Text = $"队列执行中，剩余 {pending} 个任务";
    }

    // ---------------------------------------------------------------- 日志

    private void OnRunnerOutput(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnRunnerOutput(line));
            return;
        }

        if (LogBox.Text.Length > 600_000)
        {
            LogBox.Text = LogBox.Text[^300_000..];
            LogBox.CaretIndex = LogBox.Text.Length;
        }

        LogBox.AppendText(line + Environment.NewLine);

        if (AutoScrollCheck.IsChecked == true)
        {
            LogBox.ScrollToEnd();
        }
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e) => LogBox.Clear();

    private void OnOpenLogDirectoryClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(SettingsStore.LogDirectory);
        Process.Start(new ProcessStartInfo(SettingsStore.LogDirectory) { UseShellExecute = true });
    }

    // ---------------------------------------------------------------- 顶部按钮

    private void OnOpenInstallClick(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(_install.Root) { UseShellExecute = true });

    /// <summary>启动 GPT-SoVITS 自带的 WebUI。</summary>
    private void OnOpenWebUiClick(object sender, RoutedEventArgs e)
    {
        var launcher = Path.Combine(_install.Root, "go-webui.bat");
        if (!File.Exists(launcher))
        {
            Warn($"安装目录下没有找到 go-webui.bat：{launcher}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(launcher)
            {
                WorkingDirectory = _install.Root,
                UseShellExecute = true,
            });
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Warn($"启动 WebUI 失败：{exception.Message}");
        }
    }

    /// <summary>打开导入已有模型的窗口。</summary>
    private void OnImportModelClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ImportModelWindow(_install) { Owner = this };
        dialog.ShowDialog();
    }

    private void OnChangeInstallClick(object sender, RoutedEventArgs e)
    {
        if (_runner.IsRunning)
        {
            Warn("队列正在执行，无法更换安装目录。请先停止。");
            return;
        }

        var dialog = new OpenFolderDialog { Title = "选择 GPT-SoVITS 整合包的根目录" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (!GsvInstallation.TryValidate(dialog.FolderName, out var reason))
        {
            Warn($"这个目录不是可用的 GPT-SoVITS：{reason}");
            return;
        }

        Persist();
        _state.GsvRoot = Path.GetFullPath(dialog.FolderName);
        SettingsStore.Save(_state);

        Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Arguments = string.Empty,
        });
        Application.Current.Shutdown();
    }

    // ---------------------------------------------------------------- 生命周期

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_runner.IsRunning)
        {
            var answer = MessageBox.Show(
                this,
                "队列还在执行。关闭窗口会停止训练，确定要退出吗？",
                "训练进行中",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.OK)
            {
                e.Cancel = true;
                return;
            }

            _runner.Stop();
        }

        _uiTimer.Stop();
        Persist();
    }

    private void Persist()
    {
        _state.GsvRoot = _install.Root;
        _state.Settings = _settings;
        _state.Queue = _queue.ToList();
        SettingsStore.Save(_state);
    }

    private void Warn(string message) =>
        MessageBox.Show(this, message, "无法继续", MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>一种 ASR 后端支持的尺寸、语言与精度组合。</summary>
    /// <param name="Sizes">模型尺寸候选。</param>
    /// <param name="Languages">语言候选。</param>
    /// <param name="Precisions">计算精度候选。</param>
    private sealed record AsrModelSpec(ChoiceOption[] Sizes, ChoiceOption[] Languages, ChoiceOption[] Precisions);
}
