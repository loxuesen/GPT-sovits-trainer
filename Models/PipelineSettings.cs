using System.Text.Json.Serialization;

namespace GsvTrainer.Models;

/// <summary>四个训练阶段暴露给用户调整的全部参数。</summary>
/// <remarks>
/// 字段与 GPT-SoVITS <c>webui.py</c> 中 <c>open_asr</c>、<c>open1abc</c>、<c>open1Ba</c>、<c>open1Bb</c>
/// 的入参一一对应。取值范围也照搬同一份 <c>webui.py</c> 里 <c>gr.Slider</c> 的
/// <c>minimum</c> / <c>maximum</c> / <c>step</c>，避免用户填出 WebUI 根本不允许的值。
/// 加入队列时会把当前面板的值整体复制一份存进任务，之后修改面板不会影响已排队的任务。
/// </remarks>
public sealed class PipelineSettings : ObservableObject
{
    /// <summary>v3/v4 的 LoRA 秩候选，对应 <c>gr.Radio(choices=["16","32","64","128"])</c>。</summary>
    public static readonly int[] LoraRanks = [16, 32, 64, 128];

    private string _asrModel = "Faster Whisper (多语种)";
    private string _asrModelSize = "large-v3-turbo";
    private string _asrLanguage = "auto";
    private string _asrPrecision = "float32";
    private string _asrOutputDir = "output/asr_opt";
    private string _bertDir = "GPT_SoVITS/pretrained_models/chinese-roberta-wwm-ext-large";
    private string _sslDir = "GPT_SoVITS/pretrained_models/chinese-hubert-base";
    private string _s2GPath = "GPT_SoVITS/pretrained_models/v2Pro/s2Gv2ProPlus.pth";
    private bool _skipFinishedSteps = true;
    private int _sovitsBatchSize = 4;
    private int _sovitsTotalEpoch = 8;
    private double _sovitsTextLowLrRate = 0.4;
    private int _sovitsSaveEveryEpoch = 4;
    private bool _sovitsSaveLatest = true;
    private bool _sovitsSaveEveryWeights = true;
    private bool _sovitsGradCkpt;
    private int _sovitsLoraRank = 32;
    private int _gptBatchSize = 4;
    private int _gptTotalEpoch = 15;
    private int _gptSaveEveryEpoch = 5;
    private bool _gptSaveLatest = true;
    private bool _gptSaveEveryWeights = true;
    private bool _gptDpo;
    private string _gpuNumbers = "0";
    private string _version = GsvVersions.DefaultId;
    private bool _stopQueueOnFailure;
    private int _recentExperimentDays = 7;
    private double _vramGb;

    /// <summary>ASR 模型显示名，取值来自 <c>tools/asr/config.py</c> 的 <c>asr_dict</c>。</summary>
    public string AsrModel { get => _asrModel; set => Set(ref _asrModel, value); }

    /// <summary>ASR 模型尺寸。</summary>
    public string AsrModelSize { get => _asrModelSize; set => Set(ref _asrModelSize, value); }

    /// <summary>ASR 语言；<c>auto</c> 表示由模型自动判断。</summary>
    public string AsrLanguage { get => _asrLanguage; set => Set(ref _asrLanguage, value); }

    /// <summary>ASR 计算精度。</summary>
    public string AsrPrecision { get => _asrPrecision; set => Set(ref _asrPrecision, value); }

    /// <summary>ASR 转写结果 <c>.list</c> 的输出目录。</summary>
    public string AsrOutputDir { get => _asrOutputDir; set => Set(ref _asrOutputDir, value); }

    /// <summary>预训练中文 BERT 模型目录。</summary>
    public string BertDir { get => _bertDir; set => Set(ref _bertDir, value); }

    /// <summary>预训练 SSL（CN-HuBERT）模型目录。</summary>
    public string SslDir { get => _sslDir; set => Set(ref _sslDir, value); }

    /// <summary>1A 语义 Token 提取用的 SoVITS 生成器权重。</summary>
    public string S2GPath { get => _s2GPath; set => Set(ref _s2GPath, value); }

    /// <summary>1A 阶段是否跳过已经产出结果的分步，避免重复计算。</summary>
    public bool SkipFinishedSteps { get => _skipFinishedSteps; set => Set(ref _skipFinishedSteps, value); }

    // ------------------------------------------------------------ SoVITS 训练

    /// <summary>SoVITS 每张卡的 batch size，范围 1 到 <see cref="SovitsBatchMax"/>。</summary>
    public int SovitsBatchSize { get => _sovitsBatchSize; set => Set(ref _sovitsBatchSize, value); }

    /// <summary>SoVITS 总训练轮数，范围 1 到 <see cref="SovitsEpochMax"/>。</summary>
    public int SovitsTotalEpoch { get => _sovitsTotalEpoch; set => Set(ref _sovitsTotalEpoch, value); }

    /// <summary>SoVITS 文本模块学习率权重，原版范围 0.2 到 0.6，步长 0.05。</summary>
    public double SovitsTextLowLrRate { get => _sovitsTextLowLrRate; set => Set(ref _sovitsTextLowLrRate, value); }

    /// <summary>SoVITS 保存频率，范围 1 到 <see cref="SovitsSaveEpochMax"/>。</summary>
    public int SovitsSaveEveryEpoch { get => _sovitsSaveEveryEpoch; set => Set(ref _sovitsSaveEveryEpoch, value); }

    /// <summary>SoVITS 是否仅保留最新权重以节省磁盘。</summary>
    public bool SovitsSaveLatest { get => _sovitsSaveLatest; set => Set(ref _sovitsSaveLatest, value); }

    /// <summary>SoVITS 是否在保存点同时导出可用于推理的小模型。</summary>
    public bool SovitsSaveEveryWeights { get => _sovitsSaveEveryWeights; set => Set(ref _sovitsSaveEveryWeights, value); }

    /// <summary>SoVITS 是否启用梯度检查点（省显存、更慢）；原版只在 v3/v4 下可用。</summary>
    public bool SovitsGradCkpt { get => _sovitsGradCkpt; set => Set(ref _sovitsGradCkpt, value); }

    /// <summary>SoVITS LoRA 秩，取值来自 <see cref="LoraRanks"/>；原版只在 v3/v4 下显示。</summary>
    public int SovitsLoraRank { get => _sovitsLoraRank; set => Set(ref _sovitsLoraRank, value); }

    /// <summary>SoVITS batch size 上限，与原版一致：默认值的 3 倍。</summary>
    [JsonIgnore]
    public int SovitsBatchMax => Math.Max(1, DefaultBatchSize() * 3);

    /// <summary>SoVITS 总轮数上限，与原版一致：非 v3/v4 为 25，v3/v4 为 16。</summary>
    [JsonIgnore]
    public int SovitsEpochMax => GsvVersions.Get(Version).IsV3V4 ? 16 : 25;

    /// <summary>SoVITS 保存频率上限，与原版一致：v3/v4 为 10，其余为 25。</summary>
    [JsonIgnore]
    public int SovitsSaveEpochMax => GsvVersions.Get(Version).IsV3V4 ? 10 : 25;

    /// <summary>文本模块学习率下限。</summary>
    [JsonIgnore]
    public double TextLowLrRateMin => 0.2;

    /// <summary>文本模块学习率上限。</summary>
    [JsonIgnore]
    public double TextLowLrRateMax => 0.6;

    /// <summary>文本模块学习率步长。</summary>
    [JsonIgnore]
    public double TextLowLrRateStep => 0.05;

    /// <summary>文本模块学习率是否可见；原版在 v3/v4 下隐藏该项。</summary>
    [JsonIgnore]
    public bool ShowTextLowLrRate => !GsvVersions.Get(Version).IsV3V4;

    /// <summary>LoRA 秩是否可见；原版只在 v3/v4 下显示。</summary>
    [JsonIgnore]
    public bool ShowLoraRank => GsvVersions.Get(Version).IsV3V4;

    /// <summary>梯度检查点是否可用；原版只在 v3/v4 下开放。</summary>
    [JsonIgnore]
    public bool ShowGradCkpt => GsvVersions.Get(Version).IsV3V4;

    // ------------------------------------------------------------ GPT 训练

    /// <summary>GPT 每张卡的 batch size，原版范围 1 到 40。</summary>
    public int GptBatchSize { get => _gptBatchSize; set => Set(ref _gptBatchSize, value); }

    /// <summary>GPT 总训练轮数，原版范围 2 到 50。</summary>
    public int GptTotalEpoch { get => _gptTotalEpoch; set => Set(ref _gptTotalEpoch, value); }

    /// <summary>GPT 保存频率，原版范围 1 到 50。</summary>
    public int GptSaveEveryEpoch { get => _gptSaveEveryEpoch; set => Set(ref _gptSaveEveryEpoch, value); }

    /// <summary>GPT 是否仅保留最新权重。</summary>
    public bool GptSaveLatest { get => _gptSaveLatest; set => Set(ref _gptSaveLatest, value); }

    /// <summary>GPT 是否在保存点导出小模型。</summary>
    public bool GptSaveEveryWeights { get => _gptSaveEveryWeights; set => Set(ref _gptSaveEveryWeights, value); }

    /// <summary>GPT 是否启用实验性的 DPO 训练。</summary>
    public bool GptDpo { get => _gptDpo; set => Set(ref _gptDpo, value); }

    /// <summary>GPT batch size 上限。</summary>
    [JsonIgnore]
    public int GptBatchMax => 40;

    /// <summary>GPT 总轮数下限。</summary>
    [JsonIgnore]
    public int GptEpochMin => 2;

    /// <summary>GPT 总轮数上限。</summary>
    [JsonIgnore]
    public int GptEpochMax => 50;

    /// <summary>GPT 保存频率上限。</summary>
    [JsonIgnore]
    public int GptSaveEpochMax => 50;

    // ------------------------------------------------------------ 通用

    /// <summary>训练使用的 GPU 号，<c>-</c> 分隔，例如 <c>0</c> 或 <c>0-1</c>。</summary>
    public string GpuNumbers { get => _gpuNumbers; set => Set(ref _gpuNumbers, value); }

    /// <summary>模型版本。</summary>
    public string Version
    {
        get => _version;
        set
        {
            if (!Set(ref _version, value))
            {
                return;
            }

            Raise(nameof(VersionSummary));
            Raise(nameof(SovitsBatchMax));
            Raise(nameof(SovitsEpochMax));
            Raise(nameof(SovitsSaveEpochMax));
            Raise(nameof(ShowTextLowLrRate));
            Raise(nameof(ShowLoraRank));
            Raise(nameof(ShowGradCkpt));
            ClampToLimits();
        }
    }

    /// <summary>队列中某个任务失败后是否暂停整个队列。</summary>
    public bool StopQueueOnFailure { get => _stopQueueOnFailure; set => Set(ref _stopQueueOnFailure, value); }

    /// <summary>同名实验目录距今多少天以内算「最近」，用于判断默认建议复用还是重建。</summary>
    public int RecentExperimentDays
    {
        get => _recentExperimentDays;
        set => Set(ref _recentExperimentDays, Math.Clamp(value, 1, 3650));
    }

    /// <summary>检测到的单卡最小显存（GB）；为 0 表示走 CPU。不持久化，每次启动重新探测。</summary>
    [JsonIgnore]
    public double VramGb => _vramGb;

    /// <summary>当前版本对应的权重输出目录说明，显示在参数面板上。</summary>
    [JsonIgnore]
    public string VersionSummary
    {
        get
        {
            var version = GsvVersions.Get(Version);
            return $"SoVITS → {version.SovitsWeightRoot}    GPT → {version.GptWeightRoot}";
        }
    }

    /// <summary>复制一份，用于生成任务参数快照。</summary>
    /// <returns>字段值相同的新实例。</returns>
    /// <remarks><see cref="VramGb"/> 是探测结果而非用户设置，一并带过去以便快照自带正确的上限。</remarks>
    public PipelineSettings Clone()
    {
        var clone = (PipelineSettings)MemberwiseClone();
        return clone;
    }

    /// <summary>记录显存容量，并重算与显存相关的上限。</summary>
    /// <param name="vramGb">单卡最小显存（GB）；0 表示无可用独立显卡。</param>
    public void SetVramGb(double vramGb)
    {
        if (Math.Abs(_vramGb - vramGb) < 0.001)
        {
            return;
        }

        _vramGb = vramGb;
        Raise(nameof(VramGb));
        Raise(nameof(SovitsBatchMax));
        ClampToLimits();
    }

    /// <summary>把所有取值收进各自的上限区间。</summary>
    /// <remarks>
    /// 原版靠重建滑块来约束取值；这里在版本、显存变化后主动收口，
    /// 保证队列里的参数快照不会带着越界值进训练脚本。
    /// </remarks>
    public void ClampToLimits()
    {
        SovitsBatchSize = Math.Clamp(SovitsBatchSize, 1, SovitsBatchMax);
        SovitsTotalEpoch = Math.Clamp(SovitsTotalEpoch, 1, SovitsEpochMax);
        SovitsSaveEveryEpoch = Math.Clamp(SovitsSaveEveryEpoch, 1, SovitsSaveEpochMax);
        SovitsTextLowLrRate = Math.Clamp(SovitsTextLowLrRate, TextLowLrRateMin, TextLowLrRateMax);

        if (!LoraRanks.Contains(SovitsLoraRank))
        {
            SovitsLoraRank = 32;
        }

        // 原版在非 v3/v4 下把梯度检查点置为不可交互，等价于恒为关。
        if (!ShowGradCkpt)
        {
            SovitsGradCkpt = false;
        }

        GptBatchSize = Math.Clamp(GptBatchSize, 1, GptBatchMax);
        GptTotalEpoch = Math.Clamp(GptTotalEpoch, GptEpochMin, GptEpochMax);
        GptSaveEveryEpoch = Math.Clamp(GptSaveEveryEpoch, 1, GptSaveEpochMax);
    }

    /// <summary>按检测到的显卡容量套用 GPT-SoVITS 的默认批大小与轮数。</summary>
    /// <param name="devices">可用独立显卡；为空表示走 CPU。</param>
    /// <remarks>
    /// 复刻 <c>webui.py</c> 的 <c>set_default()</c>：显存按「GiB + 0.4」估算，
    /// 非 v3/v4 的 batch 取一半，v3/v4 取八分之一。
    /// </remarks>
    public void ApplyHardwareDefaults(IReadOnlyList<GpuDevice> devices)
    {
        _vramGb = devices.Count == 0 ? 0 : devices.Min(d => d.VramGb);
        Raise(nameof(VramGb));
        Raise(nameof(SovitsBatchMax));

        var version = GsvVersions.Get(Version);
        SovitsTotalEpoch = version.IsV3V4 ? 2 : 8;
        SovitsSaveEveryEpoch = version.IsV3V4 ? 1 : 4;

        var batch = Math.Max(1, DefaultBatchSize());
        SovitsBatchSize = batch;
        GptBatchSize = batch;

        ClampToLimits();
    }

    /// <summary>仅在显卡集合发生变化（含首次运行）时套用硬件默认值。</summary>
    /// <param name="state">应用状态，用于记录这次的显卡签名。</param>
    /// <param name="gpu">本次探测结果。</param>
    /// <remarks>显存上限每次都要更新；批大小只在显卡变化时重置，避免覆盖用户调好的值。</remarks>
    public void ApplyHardwareDefaultsIfNeeded(AppState state, GpuProbeResult gpu)
    {
        SetVramGb(gpu.Devices.Count == 0 ? 0 : gpu.Devices.Min(device => device.VramGb));

        var signature = string.Join(",", gpu.Devices.Select(device => $"{device.Index}:{device.VramGb:0.#}"));
        if (string.Equals(state.LastGpuSignature, signature, StringComparison.Ordinal))
        {
            return;
        }

        ApplyHardwareDefaults(gpu.Devices);
        state.LastGpuSignature = signature;
    }

    /// <summary>把与版本绑定的路径重置为该版本的默认值。</summary>
    public void ResetVersionBoundPaths() => S2GPath = GsvVersions.Get(Version).PretrainedS2G;

    /// <summary>按原版 <c>set_default()</c> 的口径推出每张卡的默认 batch size。</summary>
    /// <returns>默认批大小，至少为 1。</returns>
    private int DefaultBatchSize()
    {
        if (_vramGb <= 0)
        {
            return 1;
        }

        var perCard = GsvVersions.Get(Version).IsV3V4 ? (_vramGb + 0.4) / 8.0 : (_vramGb + 0.4) / 2.0;
        return Math.Max(1, (int)perCard);
    }
}
