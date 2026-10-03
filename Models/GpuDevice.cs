namespace GsvTrainer.Models;

/// <summary>一块可被 GPT-SoVITS 使用的独立显卡。</summary>
/// <remarks>
/// 索引取自 <c>config.py</c> 的 <c>GPU_INDEX</c>，即 PyTorch 的设备编号；
/// 该集合已排除显存不足 4GB、算力低于 5.3 的设备，核显不会出现在其中。
/// </remarks>
public sealed class GpuDevice
{
    /// <summary>PyTorch 设备编号，训练脚本会把它写进 <c>CUDA_VISIBLE_DEVICES</c>。</summary>
    public required int Index { get; init; }

    /// <summary>显卡名称。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>显存容量（GB）；未知时为 0。</summary>
    public double VramGb { get; init; }

    /// <summary>界面展示用的文本。</summary>
    public string Display => VramGb > 0
        ? $"{Index}  {Name}   {VramGb:0.#} GB"
        : $"{Index}  {Name}";
}

/// <summary>启动时对显卡的探测结果。</summary>
public sealed class GpuProbeResult
{
    /// <summary>结果是否来自 GPT-SoVITS 自带的 <c>config.py</c>（否则为 nvidia-smi 回退结果）。</summary>
    public bool FromTorch { get; init; }

    /// <summary>是否至少有一块可用独立显卡。</summary>
    public bool IsGpuAvailable { get; init; }

    /// <summary>GPT-SoVITS 判定的是否启用半精度。</summary>
    public bool IsHalf { get; init; }

    /// <summary>PyTorch 看到的设备总数，用于区分「有卡但不可用」和「没有卡」。</summary>
    public int GpuCount { get; init; }

    /// <summary>可用独立显卡，按索引升序。</summary>
    public IReadOnlyList<GpuDevice> Devices { get; init; } = [];

    /// <summary>探测过程中的错误信息，成功时为空。</summary>
    public string? Error { get; init; }

    /// <summary>拆成 WebUI 里的 GPU 号字符串，例如 <c>0-1</c>。</summary>
    public string GpuNumbers => string.Join("-", Devices.Select(d => d.Index));

    /// <summary>没有可用显卡时的占位结果。</summary>
    /// <param name="error">失败原因。</param>
    /// <returns>一个不含任何设备的探测结果。</returns>
    public static GpuProbeResult Unavailable(string? error) => new()
    {
        FromTorch = false,
        IsGpuAvailable = false,
        IsHalf = false,
        Devices = [],
        Error = error,
    };
}
