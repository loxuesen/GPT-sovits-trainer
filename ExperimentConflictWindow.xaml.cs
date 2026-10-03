using System.Windows;
using GsvTrainer.Models;
using GsvTrainer.Services;

namespace GsvTrainer;

/// <summary>实验名与本地已有目录冲突时，问清楚是复用现有数据还是清空重建。</summary>
public partial class ExperimentConflictWindow : Window
{
    /// <summary>创建一个冲突处理窗口。</summary>
    /// <param name="snapshot">同名实验目录的现状。</param>
    /// <param name="recentDays">距今多少天以内算「最近」。</param>
    public ExperimentConflictWindow(ExperimentSnapshot snapshot, int recentDays)
    {
        InitializeComponent();

        HeaderText.Text = $"实验名「{snapshot.Name}」在本机已经存在";

        var reused = snapshot.CanReuseList && (snapshot.CreatedByPipeline || snapshot.AgeDays <= recentDays);
        var age = snapshot.NewestArtifact == DateTime.MinValue
            ? "未知"
            : $"{snapshot.NewestArtifact:yyyy-MM-dd HH:mm}（{FormatAge(snapshot.AgeDays)}）";

        var lines = new List<string>
        {
            $"目录      {snapshot.Directory}",
            $"创建时间  {(snapshot.CreatedAt == DateTime.MinValue ? "未知" : snapshot.CreatedAt.ToString("yyyy-MM-dd HH:mm"))}",
            $"最近活动  {age}",
            $"来源      {(snapshot.CreatedByPipeline ? "本流水线创建（有标记文件）" : "其它来源（没有本流水线的标记文件）")}",
            $"标注文件  {(snapshot.CanReuseList ? $"{snapshot.ListEntries} 条，可直接跑一键三连" : "不可用，需要重新做语音识别")}",
            $"已训模型  {(snapshot.HasTrainedWeights ? "权重目录下已有同名模型（重建不会删除它们）" : "无")}",
            $"已有产物  {(snapshot.Artifacts.Count == 0 ? "无" : string.Join("、", snapshot.Artifacts))}",
        };

        DetailText.Text = string.Join("\n", lines);

        ReuseButton.Content = snapshot.CanReuseList ? "复用现有数据（跳过语音识别）" : "复用现有数据（标注不可用，仍会重新识别）";
        RebuildButton.Content = "清空重建（删除上面的目录）";

        RecommendText.Text = reused
            ? $"建议：复用现有数据。这份实验{(snapshot.CreatedByPipeline ? "由本流水线创建" : $"就在 {recentDays} 天以内")}，"
              + "直接拿现有标注文件跑一键三连即可，已经算好的特征会按「跳过已完成的分步」自动复用。"
            : $"建议：清空重建。这份实验距今 {FormatAge(snapshot.AgeDays)}，"
              + $"且不是本流水线创建的（超过 {recentDays} 天视为旧实验），"
              + "直接复用旧数据容易混进对不上的样本。";

        // 把建议的那个按钮放到默认焦点上，但仍由用户决定。
        (reused ? ReuseButton : RebuildButton).IsDefault = true;
    }

    /// <summary>用户选定的处理方式。</summary>
    public ExistingExperimentAction Chosen { get; private set; } = ExistingExperimentAction.None;

    private static string FormatAge(double days) => days switch
    {
        < 1.0 / 24 => "刚刚",
        < 1 => $"{days * 24:0.#} 小时前",
        < 60 => $"{days:0.#} 天前",
        _ => $"{days / 365:0.#} 年前",
    };

    private void OnReuseClick(object sender, RoutedEventArgs e)
    {
        Chosen = ExistingExperimentAction.Reuse;
        DialogResult = true;
    }

    private void OnRebuildClick(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            $"会删除整个目录：\n\n{DetailText.Text.Split('\n')[0].Replace("目录      ", string.Empty)}\n\n"
            + "以及它在 output\\asr_opt 下的同名 .list。继续吗？",
            "确认清空重建",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.OK)
        {
            return;
        }

        Chosen = ExistingExperimentAction.Rebuild;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
