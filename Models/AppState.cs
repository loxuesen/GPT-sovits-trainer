namespace GsvTrainer.Models;

/// <summary>跨启动保留的应用状态。</summary>
public sealed class AppState
{
    /// <summary>上次使用的 GPT-SoVITS 安装目录。</summary>
    public string? GsvRoot { get; set; }

    /// <summary>上次探测到的显卡集合签名，用于判断是否需要重新套用硬件默认值。</summary>
    public string? LastGpuSignature { get; set; }

    /// <summary>参数面板的最后一次取值。</summary>
    public PipelineSettings Settings { get; set; } = new();

    /// <summary>任务队列。</summary>
    public List<TrainingTask> Queue { get; set; } = [];
}
