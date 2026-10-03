using System.Collections.ObjectModel;
using System.IO;
using GsvTrainer.Models;
using GsvTrainer.Services;
using Microsoft.Win32;

namespace GsvTrainer;

/// <summary>把外部现成的 GPT / SoVITS 权重复制进对应版本的权重目录，支持压缩包。</summary>
public partial class ImportModelWindow : System.Windows.Window
{
    private readonly GsvInstallation _install;
    private readonly ObservableCollection<ImportCandidate> _candidates = [];
    private CancellationTokenSource? _detection;
    private string? _extractRoot;

    /// <summary>创建一个导入窗口。</summary>
    /// <param name="install">已校验的 GPT-SoVITS 安装目录。</param>
    public ImportModelWindow(GsvInstallation install)
    {
        _install = install;
        InitializeComponent();

        CandidateGrid.ItemsSource = _candidates;

        VersionCombo.ItemsSource = GsvVersions.All
            .Select(version => new ChoiceOption(version.Id, version.Id))
            .ToList();
        VersionCombo.SelectedValue = GsvVersions.DefaultId;
        UpdatePreview();

        Closed += (_, _) => CleanupExtractRoot();
    }

    // ---------------------------------------------------------------- 压缩包

    private async void OnArchiveClick(object sender, System.Windows.RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = ArchiveExtractor.FileDialogFilter,
            CheckFileExists = true,
            Title = "选择包含模型的压缩包",
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        CleanupExtractRoot();
        _extractRoot = Path.Combine(
            Path.GetTempPath(),
            "GSVTrainer",
            "extract-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff"));

        ArchiveStatus.Text = $"正在解压 {Path.GetFileName(dialog.FileName)}…";
        ImportButton.IsEnabled = false;
        _candidates.Clear();
        CandidatePanel.Visibility = System.Windows.Visibility.Collapsed;

        IReadOnlyList<string> files;
        try
        {
            files = await ArchiveExtractor
                .ExtractAsync(dialog.FileName, _extractRoot, CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ArchiveStatus.Text = $"解压失败（{exception.GetType().Name}）：{exception.Message}";
            ImportButton.IsEnabled = true;
            return;
        }

        var models = files
            .Where(file => file.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase)
                           || file.EndsWith(".pth", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var model in models)
        {
            var isGpt = model.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase);
            _candidates.Add(new ImportCandidate(
                model,
                isGpt,
                ModelInspector.GuessVersionFromPath(RelativeTo(model), GsvVersions.DefaultId),
                _install.Root));
        }

        CandidatePanel.Visibility = _candidates.Count > 0
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

        UpdateCandidateSummary();
        ImportButton.IsEnabled = true;

        ArchiveStatus.Text = models.Count == 0
            ? $"{Path.GetFileName(dialog.FileName)} 里没有找到 .ckpt 或 .pth 文件。"
            : $"已解压 {Path.GetFileName(dialog.FileName)}，找到 {models.Count} 个模型。"
              + "类型按后缀判定，模型名取自文件名，版本按压缩包内的路径推测——确认无误后点「导入」。";
    }

    private string RelativeTo(string path) =>
        _extractRoot is null ? Path.GetFileName(path) : Path.GetRelativePath(_extractRoot, path);

    private void OnSelectAllClick(object sender, System.Windows.RoutedEventArgs e)
    {
        foreach (var candidate in _candidates)
        {
            candidate.Selected = true;
        }
    }

    private void OnSelectNoneClick(object sender, System.Windows.RoutedEventArgs e)
    {
        foreach (var candidate in _candidates)
        {
            candidate.Selected = false;
        }
    }

    /// <summary>逐个读文件内容确认版本。比按路径猜慢得多，但结论可靠。</summary>
    private async void OnDetectVersionsClick(object sender, System.Windows.RoutedEventArgs e)
    {
        var targets = _candidates.Where(candidate => candidate.Selected).ToList();
        if (targets.Count == 0)
        {
            ArchiveStatus.Text = "先勾选要识别的文件。";
            return;
        }

        _detection?.Cancel();
        _detection = new CancellationTokenSource();
        var token = _detection.Token;

        ImportButton.IsEnabled = false;
        var done = 0;

        foreach (var candidate in targets)
        {
            if (token.IsCancellationRequested)
            {
                break;
            }

            ArchiveStatus.Text = $"正在读取文件内容识别版本 {done + 1}/{targets.Count}：{candidate.FileName}";

            try
            {
                var detected = await ModelInspector
                    .DetectVersionAsync(_install, candidate.SourcePath, token)
                    .ConfigureAwait(true);

                if (detected is not null && GsvVersions.All.Any(version => version.Id == detected))
                {
                    candidate.Version = detected;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ArchiveStatus.Text = $"识别 {candidate.FileName} 失败：{exception.Message}";
            }

            done++;
        }

        ImportButton.IsEnabled = true;
        UpdateCandidateSummary();
        ArchiveStatus.Text = token.IsCancellationRequested
            ? "已取消识别。"
            : $"已按文件内容识别 {done} 个模型的版本。";
    }

    private void UpdateCandidateSummary()
    {
        var selected = _candidates.Count(candidate => candidate.Selected);
        CandidateSummary.Text = $"候选 {_candidates.Count} 个，已勾选 {selected} 个";
    }

    /// <summary>截图调试用：用本机真实权重文件填几条候选，便于核对候选列表的排版。</summary>
    internal void PopulateCandidatesForCapture()
    {
        foreach (var (folder, isGpt) in new[]
                 {
                     ("SoVITS_weights_v2ProPlus", false),
                     ("GPT_weights_v2ProPlus", true),
                     ("SoVITS_weights_v4", false),
                 })
        {
            var directory = Path.Combine(_install.Root, folder);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            var extension = isGpt ? ".ckpt" : ".pth";
            foreach (var file in Directory.EnumerateFiles(directory, "*" + extension).Take(2))
            {
                _candidates.Add(new ImportCandidate(
                    file,
                    isGpt,
                    GsvVersions.IdFromWeightRoot(folder) ?? GsvVersions.DefaultId,
                    _install.Root));
            }
        }

        CandidatePanel.Visibility = _candidates.Count > 0
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;
        UpdateCandidateSummary();
    }

    private void CleanupExtractRoot()    {
        if (_extractRoot is null)
        {
            return;
        }

        try
        {
            if (Directory.Exists(_extractRoot))
            {
                Directory.Delete(_extractRoot, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        _extractRoot = null;
    }

    // ---------------------------------------------------------------- 手动指定

    private void OnBrowseGptClick(object sender, System.Windows.RoutedEventArgs e)
    {
        var path = PickFile("GPT 权重 (*.ckpt)|*.ckpt|所有文件 (*.*)|*.*");
        if (path is null)
        {
            return;
        }

        GptPathBox.Text = path;
        _ = DetectVersionAsync(path);
    }

    private void OnBrowseSoVitsClick(object sender, System.Windows.RoutedEventArgs e)
    {
        var path = PickFile("SoVITS 权重 (*.pth)|*.pth|所有文件 (*.*)|*.*");
        if (path is null)
        {
            return;
        }

        SoVitsPathBox.Text = path;
        _ = DetectVersionAsync(path);
    }

    private void OnClearGptClick(object sender, System.Windows.RoutedEventArgs e) => GptPathBox.Clear();

    private void OnClearSoVitsClick(object sender, System.Windows.RoutedEventArgs e) => SoVitsPathBox.Clear();

    private string? PickFile(string filter)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void OnVersionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        => UpdatePreview();

    private void OnPathTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => UpdatePreview();

    /// <summary>预览手动指定的文件将要写入的完整路径。</summary>
    private void UpdatePreview()
    {
        if (PreviewText is null)
        {
            return;
        }

        var version = GsvVersions.Get(VersionCombo.SelectedValue as string);
        var lines = SelectedTargets(version)
            .Select(job => Path.Combine(_install.Root, job.Folder, BuildFileName(NameBox.Text, job.Source)))
            .ToList();

        PreviewText.Text = lines.Count == 0 ? "（还没有选择文件）" : string.Join("\n", lines);
    }

    private IEnumerable<(string Source, string Folder)> SelectedTargets(GsvVersion version)
    {
        var gpt = GptPathBox?.Text.Trim().Trim('"') ?? string.Empty;
        if (gpt.Length > 0)
        {
            yield return (gpt, version.GptWeightRoot);
        }

        var sovits = SoVitsPathBox?.Text.Trim().Trim('"') ?? string.Empty;
        if (sovits.Length > 0)
        {
            yield return (sovits, version.SovitsWeightRoot);
        }
    }

    /// <summary>按用户填写的名字生成目标文件名；留空则沿用源文件名。</summary>
    private static string BuildFileName(string? requestedName, string sourcePath)
    {
        var name = (requestedName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            return Path.GetFileName(sourcePath);
        }

        // 用户可能连扩展名一起粘进来，统一以源文件的扩展名为准。
        var withoutExtension = Path.GetFileNameWithoutExtension(name);
        return (withoutExtension.Length == 0 ? Path.GetFileName(sourcePath) : withoutExtension)
               + Path.GetExtension(sourcePath);
    }

    /// <summary>用整合包自带的 Python 读出模型里记录的版本。</summary>
    /// <param name="modelPath">模型文件路径。</param>
    private async Task DetectVersionAsync(string modelPath)
    {
        _detection?.Cancel();
        _detection = new CancellationTokenSource();
        var token = _detection.Token;

        DetectStatus.Text = "正在识别版本…（要加载模型，约十几秒）";

        string? detected;
        try
        {
            detected = await ModelInspector.DetectVersionAsync(_install, modelPath, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        if (detected is null)
        {
            DetectStatus.Text = "未能自动识别版本，请手动选择。";
            return;
        }

        if (GsvVersions.All.Any(version => version.Id == detected))
        {
            VersionCombo.SelectedValue = detected;
            DetectStatus.Text = $"已识别为 {detected}，版本已自动选中。";
        }
        else
        {
            DetectStatus.Text = $"识别到版本「{detected}」，不在已知版本列表里，请手动选择。";
        }
    }

    // ---------------------------------------------------------------- 导入

    private async void OnImportClick(object sender, System.Windows.RoutedEventArgs e)
    {
        var version = GsvVersions.Get(VersionCombo.SelectedValue as string);
        var name = NameBox.Text.Trim();

        if (name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Warn($"文件名不能含有这些字符：{new string(Path.GetInvalidFileNameChars())}");
            return;
        }

        var planned = new List<(string Source, string Target)>();

        foreach (var (source, folder) in SelectedTargets(version))
        {
            if (!File.Exists(source))
            {
                Warn($"文件不存在：{source}");
                return;
            }

            planned.Add((source, Path.Combine(_install.Root, folder, BuildFileName(name, source))));
        }

        planned.AddRange(_candidates
            .Where(candidate => candidate.Selected)
            .Select(candidate => (candidate.SourcePath, candidate.TargetPath)));

        if (planned.Count == 0)
        {
            Warn("没有要导入的文件：选一个压缩包，或单独指定 .ckpt / .pth。");
            return;
        }

        var conflicts = planned.Where(job => File.Exists(job.Target)).Select(job => job.Target).ToList();
        if (conflicts.Count > 0)
        {
            var preview = string.Join("\n", conflicts.Take(10));
            if (conflicts.Count > 10)
            {
                preview += $"\n… 还有 {conflicts.Count - 10} 个";
            }

            var answer = System.Windows.MessageBox.Show(
                this,
                $"有 {conflicts.Count} 个目标位置已存在同名文件，将被覆盖：\n\n{preview}\n\n继续吗？",
                "覆盖确认",
                System.Windows.MessageBoxButton.OKCancel,
                System.Windows.MessageBoxImage.Warning);

            if (answer != System.Windows.MessageBoxResult.OK)
            {
                StatusText.Text = "已取消，没有改动任何文件。";
                return;
            }
        }

        ImportButton.IsEnabled = false;
        StatusText.Text = $"正在复制 {planned.Count} 个文件…";

        var copied = new List<string>();
        var failed = new List<string>();

        try
        {
            foreach (var (source, target) in planned)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await Task.Run(() => File.Copy(source, target, overwrite: true)).ConfigureAwait(true);
                    copied.Add(Path.GetRelativePath(_install.Root, target));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failed.Add($"{Path.GetFileName(target)}：{exception.Message}");
                }
            }
        }
        finally
        {
            ImportButton.IsEnabled = true;
            UpdatePreview();
        }

        StatusText.Text = failed.Count == 0
            ? $"导入完成，共 {copied.Count} 个文件。"
            : $"导入 {copied.Count} 个，失败 {failed.Count} 个。";

        var report = new List<string>();
        if (copied.Count > 0)
        {
            report.Add($"导入成功 {copied.Count} 个：");
            report.AddRange(copied.Take(20));
            if (copied.Count > 20)
            {
                report.Add($"… 还有 {copied.Count - 20} 个");
            }
        }

        if (failed.Count > 0)
        {
            report.Add(string.Empty);
            report.Add($"失败 {failed.Count} 个：");
            report.AddRange(failed);
        }

        report.Add(string.Empty);
        report.Add("WebUI 与推理界面的模型列表里现在可以选到它们。");

        System.Windows.MessageBox.Show(
            this,
            string.Join("\n", report),
            "导入结果",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Information);
    }

    private void OnCloseClick(object sender, System.Windows.RoutedEventArgs e) => Close();

    private void Warn(string message) =>
        System.Windows.MessageBox.Show(this, message, "无法继续", System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Warning);
}
