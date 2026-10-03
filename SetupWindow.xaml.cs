using System.IO;
using System.Windows;
using GsvTrainer.Models;
using GsvTrainer.Services;
using Microsoft.Win32;

namespace GsvTrainer;

/// <summary>首次启动时用来定位 GPT-SoVITS 安装目录的窗口。</summary>
public partial class SetupWindow : Window
{
    private CancellationTokenSource? _scanCancellation;
    private Task? _scanCompletion;

    /// <summary>创建一个定位窗口。</summary>
    public SetupWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => StartScan();
        Closed += (_, _) => _scanCancellation?.Cancel();
    }

    /// <summary>用户最终确认的安装目录。</summary>
    public GsvInstallation? Selected { get; private set; }

    /// <summary>截图调试用：扫描任务，便于等待扫描结束。</summary>
    internal Task? ScanCompletion => _scanCompletion;

    /// <summary>截图调试用：当前扫描状态文本。</summary>
    internal string ScanStatusForCapture => ScanStatus.Text;

    private void StartScan()
    {
        _scanCancellation?.Cancel();
        _scanCancellation = new CancellationTokenSource();
        var token = _scanCancellation.Token;

        CandidateList.ItemsSource = null;
        CandidateList.Items.Clear();
        ConfirmButton.IsEnabled = false;
        Selected = null;
        ValidationText.Text = "正在扫描，请稍候…";

        var progress = new Progress<string>(path => ScanStatus.Text = Shorten(path));

        _scanCompletion = Task.Run(() => GsvLocator.Discover(progress, token), token)
            .ContinueWith(
                task =>
                {
                    if (task.IsCanceled || token.IsCancellationRequested)
                    {
                        return;
                    }

                    ApplyResults(task.Result);
                },
                TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>把扫描结果铺到界面上。</summary>
    /// <param name="paths">找到的安装目录；为空表示一个都没找到。</param>
    private void ApplyResults(IReadOnlyList<string> paths)
    {
        var candidates = paths
            .Select(path => new Candidate(path, Describe(path)))
            .ToList();

        CandidateList.ItemsSource = candidates;
        EmptyHint.Visibility = candidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScanStatus.Text = candidates.Count == 0
            ? "没有找到候选目录"
            : $"找到 {candidates.Count} 个候选目录";
        ValidationText.Text = candidates.Count == 0
            ? "没有自动找到。请用「手动选择目录…」指向 GPT-SoVITS 整合包的根目录。"
            : "请选择 GPT-SoVITS 整合包的根目录。";
    }

    /// <summary>截图调试用：把界面切成「一个候选都没扫到」的样子。</summary>
    internal void ApplyEmptyResultForCapture() => ApplyResults([]);

    private static string Describe(string path)
    {
        var parts = new List<string>();
        foreach (var marker in new[] { "SoVITS_weights_v2ProPlus", "SoVITS_weights", "runtime/python.exe", "logs" })
        {
            if (Directory.Exists(Path.Combine(path, marker)) || File.Exists(Path.Combine(path, marker)))
            {
                parts.Add(marker);
            }
        }

        return parts.Count == 0 ? "已通过校验" : "包含 " + string.Join("、", parts);
    }

    private static string Shorten(string path) => path.Length <= 58 ? path : path[..28] + "…" + path[^28..];

    private void OnScanClick(object sender, RoutedEventArgs e) => StartScan();

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择 GPT-SoVITS 整合包的根目录",
            Multiselect = false,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (!GsvInstallation.TryValidate(dialog.FolderName, out var reason))
        {
            ValidationText.Text = $"这个目录不是可用的 GPT-SoVITS：{reason}";
            return;
        }

        Selected = new GsvInstallation { Root = Path.GetFullPath(dialog.FolderName) };
        CandidateList.ItemsSource = new List<Candidate> { new(Selected.Root, "手动选择，已通过校验") };
        ConfirmButton.IsEnabled = true;
        ValidationText.Text = "校验通过，点击「使用这个目录」继续。";
    }

    private void OnCandidateChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (CandidateList.SelectedItem is not Candidate candidate)
        {
            ConfirmButton.IsEnabled = false;
            return;
        }

        if (GsvInstallation.TryValidate(candidate.Path, out var reason))
        {
            Selected = new GsvInstallation { Root = candidate.Path };
            ConfirmButton.IsEnabled = true;
            ValidationText.Text = "校验通过，点击「使用这个目录」继续。";
        }
        else
        {
            Selected = null;
            ConfirmButton.IsEnabled = false;
            ValidationText.Text = $"这个目录不可用：{reason}";
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (Selected is null)
        {
            return;
        }

        var state = SettingsStore.Load();
        state.GsvRoot = Selected.Root;
        SettingsStore.Save(state);

        _scanCancellation?.Cancel();
        DialogResult = true;
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        _scanCancellation?.Cancel();
        DialogResult = false;
    }

    /// <summary>候选安装目录。</summary>
    /// <param name="Path">目录绝对路径。</param>
    /// <param name="Detail">给用户看的补充说明。</param>
    private sealed record Candidate(string Path, string Detail);
}
