using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace GsvTrainer.Models;

/// <summary>队列中一个训练任务的状态。</summary>
public enum TaskState
{
    /// <summary>尚未开始。</summary>
    Pending,

    /// <summary>正在执行。</summary>
    Running,

    /// <summary>全部四个阶段成功结束。</summary>
    Success,

    /// <summary>中途失败并被中止。</summary>
    Failed,

    /// <summary>被用户停止。</summary>
    Cancelled,
}

/// <summary>加入队列时对同名实验目录的处理方式。</summary>
public enum ExistingExperimentAction
{
    /// <summary>没有同名实验，正常从头执行。</summary>
    None = 0,

    /// <summary>复用已有数据集：跳过语音识别，直接用现有标注文件跑一键三连。</summary>
    Reuse = 1,

    /// <summary>清空重建：删除已有实验目录与旧标注文件，从头执行。</summary>
    Rebuild = 2,
}

/// <summary>队列中的一个角色训练任务：一个实验名加一个语音目录，配一份参数快照。</summary>
public sealed class TrainingTask : INotifyPropertyChanged
{
    private TaskState _state = TaskState.Pending;
    private string _stage = "等待中";
    private string _detail = string.Empty;
    private double _progress;
    private DateTime? _startedAt;
    private DateTime? _finishedAt;
    private string? _errorMessage;

    /// <summary>稳定标识，用于持久化与日志文件命名。</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

    /// <summary>角色名，同时作为 GPT-SoVITS 的 <c>exp_name</c> 与 <c>logs</c> 下的实验目录名。</summary>
    public string CharacterName { get; set; } = string.Empty;

    /// <summary>该角色已切好的语音片段目录。</summary>
    public string AudioDir { get; set; } = string.Empty;

    /// <summary>加入队列那一刻的参数快照。</summary>
    public PipelineSettings Settings { get; set; } = new();

    /// <summary>加入队列时对同名实验目录选定的处理方式。</summary>
    public ExistingExperimentAction ExistingAction { get; set; } = ExistingExperimentAction.None;

    /// <summary>当前状态。</summary>
    public TaskState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                Raise(nameof(StateText));
                Raise(nameof(StateBrushKey));
            }
        }
    }

    /// <summary>当前所处阶段的界面文本。</summary>
    public string Stage
    {
        get => _stage;
        set => Set(ref _stage, value);
    }

    /// <summary>阶段内的补充说明，例如当前处理到的文件或 epoch。</summary>
    public string Detail
    {
        get => _detail;
        set => Set(ref _detail, value);
    }

    /// <summary>当前阶段进度，取值 0 到 1。</summary>
    public double Progress
    {
        get => _progress;
        set => Set(ref _progress, value);
    }

    /// <summary>开始时间。</summary>
    public DateTime? StartedAt
    {
        get => _startedAt;
        set
        {
            if (Set(ref _startedAt, value))
            {
                Raise(nameof(DurationText));
            }
        }
    }

    /// <summary>结束时间。</summary>
    public DateTime? FinishedAt
    {
        get => _finishedAt;
        set
        {
            if (Set(ref _finishedAt, value))
            {
                Raise(nameof(DurationText));
            }
        }
    }

    /// <summary>失败原因。</summary>
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => Set(ref _errorMessage, value);
    }

    /// <summary>本次任务的完整日志文件路径。</summary>
    public string? LogFile { get; set; }

    /// <summary>状态的中文文本。</summary>
    [JsonIgnore]
    public string StateText => State switch
    {
        TaskState.Pending => "等待",
        TaskState.Running => "训练中",
        TaskState.Success => "已完成",
        TaskState.Failed => "失败",
        TaskState.Cancelled => "已停止",
        _ => State.ToString(),
    };

    /// <summary>状态对应的画刷资源键，供 XAML 直接绑定。</summary>
    [JsonIgnore]
    public string StateBrushKey => State switch
    {
        TaskState.Running => "RunBrush",
        TaskState.Success => "OkBrush",
        TaskState.Failed => "FailBrush",
        _ => "MutedBrush",
    };

    /// <summary>耗时文本。</summary>
    [JsonIgnore]
    public string DurationText
    {
        get
        {
            if (StartedAt is not { } start)
            {
                return string.Empty;
            }

            var end = FinishedAt ?? DateTime.Now;
            var span = end - start;
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
                : $"{span.Minutes:00}:{span.Seconds:00}";
        }
    }

    /// <summary>让界面重新读取耗时文本，供刷新计时器调用。</summary>
    public void RefreshDuration() => Raise(nameof(DurationText));

    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
