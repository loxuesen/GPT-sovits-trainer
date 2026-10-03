namespace GsvTrainer.Models;

/// <summary>
/// 一个 GPT-SoVITS 模型版本，以及由它派生的预训练权重、权重输出目录、训练脚本与配置文件。
/// </summary>
/// <remarks>
/// 取值与 GPT-SoVITS <c>config.py</c> 中的 <c>pretrained_sovits_name</c>、<c>pretrained_gpt_name</c>、
/// <c>SoVITS_weight_version2root</c>、<c>GPT_weight_version2root</c>，以及 <c>webui.py</c> 中
/// <c>open1Ba</c>/<c>open1Bb</c> 对版本的分支判断保持一致。
/// </remarks>
public sealed class GsvVersion
{
    /// <summary>版本标识，与 GPT-SoVITS 的 <c>os.environ["version"]</c> 取值相同。</summary>
    public required string Id { get; init; }

    /// <summary>SoVITS 生成器预训练权重，写入训练配置的 <c>train.pretrained_s2G</c>。</summary>
    public required string PretrainedS2G { get; init; }

    /// <summary>GPT 预训练权重，写入训练配置的 <c>pretrained_s1</c>。</summary>
    public required string PretrainedS1 { get; init; }

    /// <summary>SoVITS 训练产物的输出目录。</summary>
    public required string SovitsWeightRoot { get; init; }

    /// <summary>GPT 训练产物的输出目录。</summary>
    public required string GptWeightRoot { get; init; }

    /// <summary>v2Pro 与 v2ProPlus 额外训练说话人向量，1A 阶段需要补跑 <c>2-get-sv.py</c>。</summary>
    public bool IsPro => Id is "v2Pro" or "v2ProPlus";

    /// <summary>v3/v4 走 LoRA 训练脚本，且默认轮数与显存占用与其它版本不同。</summary>
    public bool IsV3V4 => Id is "v3" or "v4";

    /// <summary>判别器预训练权重，由生成器权重名中的 <c>s2G</c> 换成 <c>s2D</c> 得到。</summary>
    public string PretrainedS2D => ReplaceS2GWithS2D(PretrainedS2G);

    /// <summary>SoVITS 训练配置文件；仅 v2Pro 系列有独立配置。</summary>
    public string S2ConfigFile => IsPro ? $"GPT_SoVITS/configs/s2{Id}.json" : "GPT_SoVITS/configs/s2.json";

    /// <summary>GPT 训练配置文件。</summary>
    public string S1ConfigFile => Id == "v1" ? "GPT_SoVITS/configs/s1longer.yaml" : "GPT_SoVITS/configs/s1longer-v2.yaml";

    /// <summary>SoVITS 训练入口脚本。</summary>
    public string S2TrainScript => IsV3V4 ? "GPT_SoVITS/s2_train_v3_lora.py" : "GPT_SoVITS/s2_train.py";

    /// <inheritdoc />
    public override string ToString() => Id;

    private static string ReplaceS2GWithS2D(string s2GPath)
    {
        var index = s2GPath.LastIndexOf("s2G", StringComparison.Ordinal);
        return index < 0 ? s2GPath : string.Concat(s2GPath.AsSpan(0, index), "s2D", s2GPath.AsSpan(index + 3));
    }
}

/// <summary>GPT-SoVITS 支持的模型版本目录。</summary>
public static class GsvVersions
{
    /// <summary>新建任务时默认选用的版本。</summary>
    public const string DefaultId = "v2ProPlus";

    /// <summary>全部版本，顺序与 WebUI 的版本单选按钮一致。</summary>
    public static readonly IReadOnlyList<GsvVersion> All =
    [
        new GsvVersion
        {
            Id = "v1",
            SovitsWeightRoot = "SoVITS_weights",
            GptWeightRoot = "GPT_weights",
            PretrainedS2G = "GPT_SoVITS/pretrained_models/s2G488k.pth",
            PretrainedS1 = "GPT_SoVITS/pretrained_models/s1bert25hz-2kh-longer-epoch=68e-step=50232.ckpt",
        },
        new GsvVersion
        {
            Id = "v2",
            SovitsWeightRoot = "SoVITS_weights_v2",
            GptWeightRoot = "GPT_weights_v2",
            PretrainedS2G = "GPT_SoVITS/pretrained_models/gsv-v2final-pretrained/s2G2333k.pth",
            PretrainedS1 = "GPT_SoVITS/pretrained_models/gsv-v2final-pretrained/s1bert25hz-5kh-longer-epoch=12-step=369668.ckpt",
        },
        new GsvVersion
        {
            Id = "v3",
            SovitsWeightRoot = "SoVITS_weights_v3",
            GptWeightRoot = "GPT_weights_v3",
            PretrainedS2G = "GPT_SoVITS/pretrained_models/s2Gv3.pth",
            PretrainedS1 = "GPT_SoVITS/pretrained_models/s1v3.ckpt",
        },
        new GsvVersion
        {
            Id = "v4",
            SovitsWeightRoot = "SoVITS_weights_v4",
            GptWeightRoot = "GPT_weights_v4",
            PretrainedS2G = "GPT_SoVITS/pretrained_models/gsv-v4-pretrained/s2Gv4.pth",
            PretrainedS1 = "GPT_SoVITS/pretrained_models/s1v3.ckpt",
        },
        new GsvVersion
        {
            Id = "v2Pro",
            SovitsWeightRoot = "SoVITS_weights_v2Pro",
            GptWeightRoot = "GPT_weights_v2Pro",
            PretrainedS2G = "GPT_SoVITS/pretrained_models/v2Pro/s2Gv2Pro.pth",
            PretrainedS1 = "GPT_SoVITS/pretrained_models/s1v3.ckpt",
        },
        new GsvVersion
        {
            Id = "v2ProPlus",
            SovitsWeightRoot = "SoVITS_weights_v2ProPlus",
            GptWeightRoot = "GPT_weights_v2ProPlus",
            PretrainedS2G = "GPT_SoVITS/pretrained_models/v2Pro/s2Gv2ProPlus.pth",
            PretrainedS1 = "GPT_SoVITS/pretrained_models/s1v3.ckpt",
        },
    ];

    /// <summary>按标识取版本；未知标识回退到默认版本。</summary>
    /// <param name="id">版本标识，例如 <c>v2ProPlus</c>。</param>
    /// <returns>对应的版本定义。</returns>
    public static GsvVersion Get(string? id) =>
        All.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? All.First(v => v.Id == DefaultId);

    /// <summary>按权重目录名反查版本标识。</summary>
    /// <param name="weightRoot">权重目录名，例如 <c>SoVITS_weights_v2ProPlus</c>。</param>
    /// <returns>版本标识；不是已知权重目录时为 <see langword="null"/>。</returns>
    public static string? IdFromWeightRoot(string weightRoot) =>
        All.FirstOrDefault(version =>
            string.Equals(version.SovitsWeightRoot, weightRoot, StringComparison.OrdinalIgnoreCase)
            || string.Equals(version.GptWeightRoot, weightRoot, StringComparison.OrdinalIgnoreCase))?.Id;
}
