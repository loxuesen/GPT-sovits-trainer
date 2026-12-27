using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>流水线某个阶段执行失败。</summary>
public sealed class PipelineStageException : Exception
{
    /// <summary>创建一个阶段失败异常。</summary>
    /// <param name="stage">失败的阶段名。</param>
    /// <param name="message">失败原因。</param>
    public PipelineStageException(string stage, string message) : base($"[{stage}] {message}")
    {
        Stage = stage;
    }

    /// <summary>失败的阶段名。</summary>
    public string Stage { get; }
}

/// <summary>一次流水线运行所需的全部上下文。</summary>
public sealed class PipelineContext
{
    /// <summary>已校验的 GPT-SoVITS 安装目录。</summary>
    public required GsvInstallation Install { get; init; }

    /// <summary>正在执行的任务，参数取自它的快照。</summary>
    public required TrainingTask Task { get; init; }

    /// <summary>启动时探测到的显卡信息。</summary>
    public required GpuProbeResult Gpu { get; init; }

    /// <summary>接收子进程输出的一行。</summary>
    public required Action<string> Log { get; init; }

    /// <summary>上报阶段名、细节文本与阶段内进度。</summary>
    public required Action<string, string, double> Report { get; init; }
}

/// <summary>
/// 按「语音识别 → 1A 训练集格式化 → SoVITS 训练 → GPT 训练」的顺序驱动 GPT-SoVITS 的四个脚本。
/// </summary>
/// <remarks>
/// 每一步都复刻 <c>webui.py</c> 中 <c>open_asr</c>、<c>open1abc</c>、<c>open1Ba</c>、<c>open1Bb</c>
/// 的命令行与环境变量，因此产出的模型与 WebUI 手工操作完全一致。所有子进程的工作目录都是
/// 安装根目录，因为训练配置里的 <c>logs/&lt;实验名&gt;</c> 等路径都是相对于它解析的。
/// </remarks>
public static class GsvPipeline
{
    /// <summary>阶段一：语音识别。</summary>
    public const string StageAsr = "语音识别";

    /// <summary>阶段二：1A 训练集格式化（一键三连）。</summary>
    public const string StageFormat = "1A 训练集格式化";

    /// <summary>阶段三：SoVITS 训练。</summary>
    public const string StageSovits = "SoVITS 训练";

    /// <summary>阶段四：GPT 训练。</summary>
    public const string StageGpt = "GPT 训练";

    private const string SvPath = "GPT_SoVITS/pretrained_models/sv/pretrained_eres2netv2w24s4ep4.ckpt";

    private static readonly string[] AudioExtensions =
        [".wav", ".mp3", ".flac", ".ogg", ".m4a", ".aac", ".wma", ".opus", ".aiff"];

    private static readonly Regex PercentPattern = new(@"(\d{1,3})%\|", RegexOptions.Compiled);
    private static readonly Regex EpochPattern = new(@"Epoch\s+(\d+)", RegexOptions.Compiled);

    /// <summary>在执行前校验任务参数，尽早给出可读的错误。</summary>
    /// <param name="task">待校验的任务。</param>
    /// <param name="install">已校验的安装目录。</param>
    /// <exception cref="PipelineStageException">参数不满足执行条件。</exception>
    public static void Validate(TrainingTask task, GsvInstallation install)
    {
        var name = task.CharacterName?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new PipelineStageException("任务", "角色名不能为空。");
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new PipelineStageException("任务", $"角色名含有不能用作文件夹名的字符：{name}");
        }

        var version = GsvVersions.Get(task.Settings.Version);
        var expDir = Path.Combine(install.ExpRoot, name);
        if (File.Exists(expDir))
        {
            throw new PipelineStageException("任务", $"logs 下已存在同名文件，无法创建实验目录：{expDir}");
        }

        if (!Directory.Exists(task.AudioDir))
        {
            throw new PipelineStageException(StageAsr, $"语音目录不存在：{task.AudioDir}");
        }

        if (!Directory.EnumerateFiles(task.AudioDir)
                .Any(file => AudioExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)))
        {
            throw new PipelineStageException(StageAsr, $"语音目录里没有找到音频文件：{task.AudioDir}");
        }

        foreach (var required in new[] { version.S2ConfigFile, version.S1ConfigFile, version.S2TrainScript })
        {
            var full = Path.Combine(install.Root, required.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                throw new PipelineStageException("任务", $"安装目录缺少 {required}，该版本可能尚未部署。");
            }
        }

        foreach (var pretrained in new[] { version.PretrainedS2G, version.PretrainedS2D, version.PretrainedS1 })
        {
            var full = Path.Combine(install.Root, pretrained.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
            {
                throw new PipelineStageException("任务", $"缺少 {version.Id} 的预训练权重：{pretrained}");
            }
        }
    }

    /// <summary>算出语音识别阶段会写出的标注文件路径。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="settings">参数，提供标注输出目录。</param>
    /// <param name="audioDir">语音片段目录。</param>
    /// <returns>标注文件 <c>.list</c> 的绝对路径。</returns>
    public static string ResolveListPath(GsvInstallation install, PipelineSettings settings, string audioDir) =>
        Path.Combine(install.Resolve(settings.AsrOutputDir), Path.GetFileName(TrimSeparators(audioDir)) + ".list");

    /// <summary>GPT 权重的默认保存目录，对应原版 <c>config.py</c> 的 <c>GPT_weight_version2root</c>。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="version">模型版本。</param>
    /// <returns>与 WebUI 相同的默认 GPT 权重目录，已解析成绝对路径。</returns>
    public static string ResolveGptWeightDirectory(GsvInstallation install, GsvVersion version) =>
        install.Resolve(version.GptWeightRoot);

    /// <summary>算出 GPT 训练结束前最后一个会触发保存的轮次（从 1 开始）。</summary>
    /// <param name="saveEvery">实际写入配置的保存频率。</param>
    /// <param name="totalEpoch">总训练轮数。</param>
    /// <returns>最后一个保存轮次。</returns>
    /// <remarks>
    /// s1_train 用 <c>(current_epoch + 1) % save_every_n_epoch == 0</c> 判断是否保存，
    /// 所以命名的轮次是保存频率的整数倍，不一定是总轮数。
    /// </remarks>
    public static int LastGptSaveEpoch(int saveEvery, int totalEpoch)
    {
        var every = EffectiveSaveEvery(saveEvery, totalEpoch);
        return Math.Max(every, totalEpoch / every * every);
    }

    /// <summary>依次跑完四个阶段。</summary>
    /// <param name="context">运行上下文。</param>
    /// <param name="cancellationToken">用于中途停止。</param>
    public static async Task RunAsync(PipelineContext context, CancellationToken cancellationToken)
    {
        var settings = context.Task.Settings;
        var version = GsvVersions.Get(settings.Version);
        var baseEnvironment = GsvEnvironment.BuildBaseEnvironment(context.Install, version);
        var listPath = ResolveListPath(context.Install, settings, context.Task.AudioDir);

        if (context.Task.ExistingAction == ExistingExperimentAction.Rebuild)
        {
            context.Log($"[任务] 清空重建：删除实验目录与旧标注文件。");
            ExperimentProbe.Remove(context.Install, context.Task.CharacterName.Trim(), listPath);
        }

        if (context.Task.ExistingAction == ExistingExperimentAction.Reuse && IsUsableList(listPath))
        {
            context.Log($"[{StageAsr}] 复用现有标注文件，跳过语音识别：{listPath}");
            context.Report(StageAsr, "复用现有标注文件", 1);
        }
        else
        {
            if (context.Task.ExistingAction == ExistingExperimentAction.Reuse)
            {
                context.Log($"[{StageAsr}] 标记为复用，但找不到可用标注文件，改为重新转写：{listPath}");
            }

            listPath = await RunAsrAsync(context, baseEnvironment, cancellationToken).ConfigureAwait(false);
        }

        await RunFormattingAsync(context, baseEnvironment, version, listPath, cancellationToken).ConfigureAwait(false);
        await RunSovitsAsync(context, baseEnvironment, version, cancellationToken).ConfigureAwait(false);
        await RunGptAsync(context, baseEnvironment, version, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>只运行其中一个阶段，用于单步重跑与自检。</summary>
    /// <param name="context">运行上下文。</param>
    /// <param name="stage">阶段名，取 <see cref="StageAsr"/> 等常量之一。</param>
    /// <param name="cancellationToken">用于中途停止。</param>
    /// <exception cref="PipelineStageException">阶段名未知，或该阶段缺少前置产物。</exception>
    public static async Task RunStageAsync(PipelineContext context, string stage, CancellationToken cancellationToken)
    {
        var version = GsvVersions.Get(context.Task.Settings.Version);
        var environment = GsvEnvironment.BuildBaseEnvironment(context.Install, version);

        switch (stage)
        {
            case StageAsr:
                await RunAsrAsync(context, environment, cancellationToken).ConfigureAwait(false);
                break;

            case StageFormat:
            {
                var listPath = ResolveListPath(context.Install, context.Task.Settings, context.Task.AudioDir);
                if (!File.Exists(listPath))
                {
                    throw new PipelineStageException(StageFormat, $"找不到标注文件：{listPath}，请先执行语音识别。");
                }

                await RunFormattingAsync(context, environment, version, listPath, cancellationToken).ConfigureAwait(false);
                break;
            }

            case StageSovits:
                await RunSovitsAsync(context, environment, version, cancellationToken).ConfigureAwait(false);
                break;

            case StageGpt:
                await RunGptAsync(context, environment, version, cancellationToken).ConfigureAwait(false);
                break;

            default:
                throw new PipelineStageException(stage, "未知阶段。");
        }
    }

    private static async Task<string> RunAsrAsync(
        PipelineContext context,
        Dictionary<string, string> environment,
        CancellationToken cancellationToken)
    {
        var settings = context.Task.Settings;
        var audioDirectory = TrimSeparators(context.Task.AudioDir);
        var outputDirectory = context.Install.Resolve(settings.AsrOutputDir);
        Directory.CreateDirectory(outputDirectory);

        var listPath = ResolveListPath(context.Install, settings, audioDirectory);
        context.Report(StageAsr, "正在加载 ASR 模型（首次使用会自动下载）", 0.01);
        context.Log($"[{StageAsr}] 输入目录：{audioDirectory}");
        context.Log($"[{StageAsr}] 标注输出：{listPath}");

        var script = settings.AsrModel.Contains("达摩", StringComparison.Ordinal) ? "funasr_asr.py" : "fasterwhisper_asr.py";
        var arguments = new[]
        {
            "-s", $"tools/asr/{script}",
            "-i", audioDirectory,
            "-o", outputDirectory,
            "-s", settings.AsrModelSize,
            "-l", settings.AsrLanguage,
            "-p", settings.AsrPrecision,
        };

        var exitCode = await ExecAsync(
            context,
            arguments,
            environment,
            line =>
            {
                if (TryPercent(line, out var percent))
                {
                    context.Report(StageAsr, Tail(line), Math.Clamp(percent, 0, 1));
                }
            },
            cancellationToken).ConfigureAwait(false);

        EnsureCancelled(cancellationToken);

        // faster-whisper 在本机会在解释器收尾阶段以 0xC0000409 结束，但转写与写盘都已完成。
        // WebUI 从不检查退出码，所以从不暴露；这里以标注文件是否可用为准，退出码只作为提示。
        if (!IsUsableList(listPath))
        {
            throw new PipelineStageException(
                StageAsr,
                $"未生成可用的标注文件（{listPath}），子进程退出码 {FormatExitCode(exitCode)}。");
        }

        if (exitCode != 0)
        {
            context.Log($"[{StageAsr}] 提示：子进程退出码 {FormatExitCode(exitCode)}，但标注文件已正常写出，继续执行。");
        }

        context.Report(StageAsr, "转写完成", 1);
        return listPath;
    }

    /// <summary>判断 ASR 产出的标注文件是否可用。</summary>
    /// <param name="path">标注文件路径。</param>
    /// <returns>存在且至少有一行是「路径|说话人|语种|文本」四段式时为 <see langword="true"/>。</returns>
    private static bool IsUsableList(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return File.ReadLines(path).Any(line => line.Split('|').Length == 4);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>把退出码格式化成十进制加十六进制，便于对照 Windows 错误码。</summary>
    /// <param name="exitCode">进程退出码。</param>
    /// <returns>形如 <c>-1073740791 / 0xC0000409</c> 的文本。</returns>
    private static string FormatExitCode(int exitCode) => $"{exitCode} / 0x{exitCode:X8}";

    private static async Task RunFormattingAsync(
        PipelineContext context,
        Dictionary<string, string> environment,
        GsvVersion version,
        string listPath,
        CancellationToken cancellationToken)
    {
        var settings = context.Task.Settings;
        var expName = context.Task.CharacterName.Trim();
        var audioDirectory = TrimSeparators(context.Task.AudioDir);
        var expRelative = $"logs/{expName}";
        var expAbsolute = Path.Combine(context.Install.ExpRoot, expName);
        Directory.CreateDirectory(expAbsolute);

        // 打上「本流水线创建」的标记，下次同名冲突时才知道这份数据是自己人留下的。
        ExperimentProbe.WriteMarker(context.Install, expName, context.Task);

        var gpuParts = settings.GpuNumbers.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (gpuParts.Length == 0)
        {
            gpuParts = ["0"];
        }

        var isHalf = context.Gpu.IsHalf ? "True" : "False";
        var shared = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["inp_text"] = listPath,
            ["inp_wav_dir"] = audioDirectory,
            ["exp_name"] = expName,
            ["opt_dir"] = expRelative,
            ["is_half"] = isHalf,
        };

        // 1Aa 文本分词与 BERT 特征提取
        var nameToTextPath = Path.Combine(expAbsolute, "2-name2text.txt");
        if (!settings.SkipFinishedSteps || !HasContent(nameToTextPath, minimumLines: 2))
        {
            context.Report(StageFormat, "1Aa 文本分词与特征提取", 0.05);
            await RunPartsAsync(
                context,
                environment,
                gpuParts,
                "GPT_SoVITS/prepare_datasets/1-get-text.py",
                _ => Merge(shared, ("bert_pretrained_dir", settings.BertDir)),
                cancellationToken).ConfigureAwait(false);

            MergeParts(expAbsolute, "2-name2text-{0}.txt", gpuParts.Length, nameToTextPath, header: null);
            context.Log($"[{StageFormat}] 已合并文本标注：{nameToTextPath}");
        }
        else
        {
            context.Log($"[{StageFormat}] 复用已有文本标注：{nameToTextPath}");
        }

        // 1Ab 语音自监督特征提取
        context.Report(StageFormat, "1Ab 语音自监督特征提取", 0.32);
        await RunPartsAsync(
            context,
            environment,
            gpuParts,
            "GPT_SoVITS/prepare_datasets/2-get-hubert-wav32k.py",
            _ => Merge(shared, ("cnhubert_base_dir", settings.SslDir), ("sv_path", SvPath)),
            cancellationToken).ConfigureAwait(false);

        // v2Pro 系列额外提取说话人向量
        if (version.IsPro)
        {
            context.Report(StageFormat, "1Ab+ 说话人向量提取", 0.62);
            await RunPartsAsync(
                context,
                environment,
                gpuParts,
                "GPT_SoVITS/prepare_datasets/2-get-sv.py",
                _ => Merge(shared, ("cnhubert_base_dir", settings.SslDir), ("sv_path", SvPath)),
                cancellationToken).ConfigureAwait(false);
        }

        // 1Ac 语义 Token 提取
        var semanticPath = Path.Combine(expAbsolute, "6-name2semantic.tsv");
        if (!settings.SkipFinishedSteps || !HasContent(semanticPath, minimumBytes: 31))
        {
            context.Report(StageFormat, "1Ac 语义 Token 提取", version.IsPro ? 0.7 : 0.62);
            await RunPartsAsync(
                context,
                environment,
                gpuParts,
                "GPT_SoVITS/prepare_datasets/3-get-semantic.py",
                _ => Merge(
                    shared,
                    ("pretrained_s2G", settings.S2GPath),
                    ("s2config_path", version.S2ConfigFile)),
                cancellationToken).ConfigureAwait(false);

            MergeParts(expAbsolute, "6-name2semantic-{0}.tsv", gpuParts.Length, semanticPath, "item_name\tsemantic_audio");
            context.Log($"[{StageFormat}] 已合并语义 Token：{semanticPath}");
        }
        else
        {
            context.Log($"[{StageFormat}] 复用已有语义 Token：{semanticPath}");
        }

        context.Report(StageFormat, "一键三连完成", 1);
    }

    /// <summary>把保存频率收进总轮数之内。</summary>
    /// <param name="requested">用户设置的保存频率。</param>
    /// <param name="totalEpoch">总训练轮数。</param>
    /// <returns>不会超过总轮数的保存频率。</returns>
    /// <remarks>
    /// 两个训练脚本都用 <c>(epoch + 1) % save_every == 0</c> 判断是否保存。保存频率大于总轮数时
    /// 这个条件永不成立，一个 checkpoint 都不会写，最终也导不出可用于推理的模型。原版 WebUI 同样如此。
    /// </remarks>
    public static int EffectiveSaveEvery(int requested, int totalEpoch) =>
        Math.Clamp(requested, 1, Math.Max(1, totalEpoch));

    /// <summary>按 WebUI 的规则生成 SoVITS 训练配置。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="task">任务，提供实验名与参数。</param>
    /// <param name="gpu">显卡信息，决定是否因关闭半精度而减半 batch。</param>
    /// <param name="version">模型版本。</param>
    /// <param name="effectiveBatchSize">实际写入配置的 batch size。</param>
    /// <returns>序列化后的 JSON 配置文本。</returns>
    public static string BuildSovitsConfig(
        GsvInstallation install,
        TrainingTask task,
        GpuProbeResult gpu,
        GsvVersion version,
        out int effectiveBatchSize)
    {
        var settings = task.Settings;
        var expName = task.CharacterName.Trim();
        var expRelative = $"logs/{expName}";

        var configPath = Path.Combine(install.Root, version.S2ConfigFile.Replace('/', Path.DirectorySeparatorChar));
        var node = JsonNode.Parse(File.ReadAllText(configPath))
                   ?? throw new PipelineStageException(StageSovits, $"无法解析配置：{configPath}");

        var batchSize = gpu.IsHalf ? settings.SovitsBatchSize : Math.Max(1, settings.SovitsBatchSize / 2);
        effectiveBatchSize = batchSize;

        var train = node["train"]!.AsObject();
        train["batch_size"] = batchSize;
        train["epochs"] = settings.SovitsTotalEpoch;
        train["text_low_lr_rate"] = settings.SovitsTextLowLrRate;
        train["pretrained_s2G"] = version.PretrainedS2G;
        train["pretrained_s2D"] = version.PretrainedS2D;
        train["if_save_latest"] = settings.SovitsSaveLatest;
        train["if_save_every_weights"] = settings.SovitsSaveEveryWeights;
        train["save_every_epoch"] = EffectiveSaveEvery(settings.SovitsSaveEveryEpoch, settings.SovitsTotalEpoch);
        train["gpu_numbers"] = settings.GpuNumbers;
        train["grad_ckpt"] = settings.SovitsGradCkpt;
        train["lora_rank"] = settings.SovitsLoraRank;
        if (!gpu.IsHalf)
        {
            train["fp16_run"] = false;
        }

        node["model"]!["version"] = version.Id;
        node["data"]!["exp_dir"] = expRelative;
        node["s2_ckpt_dir"] = expRelative;
        node["save_weight_dir"] = version.SovitsWeightRoot;
        node["name"] = expName;
        node["version"] = version.Id;

        return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>按 WebUI 的规则生成 GPT 训练配置。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="task">任务，提供实验名与参数。</param>
    /// <param name="gpu">显卡信息，决定是否因关闭半精度而减半 batch。</param>
    /// <param name="version">模型版本。</param>
    /// <param name="effectiveBatchSize">实际写入配置的 batch size。</param>
    /// <returns>改写后的 YAML 文本。</returns>
    public static string BuildGptConfig(
        GsvInstallation install,
        TrainingTask task,
        GpuProbeResult gpu,
        GsvVersion version,
        out int effectiveBatchSize)
    {
        var settings = task.Settings;
        var expName = task.CharacterName.Trim();
        var expRelative = $"logs/{expName}";
        var gptWeightDirectory = ResolveGptWeightDirectory(install, version);

        var configPath = Path.Combine(install.Root, version.S1ConfigFile.Replace('/', Path.DirectorySeparatorChar));
        var template = File.ReadAllText(configPath);

        effectiveBatchSize = gpu.IsHalf ? settings.GptBatchSize : Math.Max(1, settings.GptBatchSize / 2);

        var overrides = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["train.batch_size"] = YamlLite.Number(effectiveBatchSize),
            ["train.epochs"] = YamlLite.Number(settings.GptTotalEpoch),
            ["train.save_every_n_epoch"] = YamlLite.Number(EffectiveSaveEvery(settings.GptSaveEveryEpoch, settings.GptTotalEpoch)),
            ["train.if_save_every_weights"] = YamlLite.Bool(settings.GptSaveEveryWeights),
            ["train.if_save_latest"] = YamlLite.Bool(settings.GptSaveLatest),
            ["train.if_dpo"] = YamlLite.Bool(settings.GptDpo),
            ["train.half_weights_save_dir"] = YamlLite.Scalar(gptWeightDirectory),
            ["train.exp_name"] = YamlLite.Scalar(expName),
            ["pretrained_s1"] = YamlLite.Scalar(version.PretrainedS1),
            ["train_semantic_path"] = YamlLite.Scalar($"{expRelative}/6-name2semantic.tsv"),
            ["train_phoneme_path"] = YamlLite.Scalar($"{expRelative}/2-name2text.txt"),
            ["output_dir"] = YamlLite.Scalar($"{expRelative}/logs_s1_{version.Id}"),
        };

        if (!gpu.IsHalf)
        {
            overrides["train.precision"] = YamlLite.Scalar("32");
        }

        return YamlLite.ApplyOverrides(template, overrides);
    }

    private static async Task RunSovitsAsync(
        PipelineContext context,
        Dictionary<string, string> environment,
        GsvVersion version,
        CancellationToken cancellationToken)
    {
        var settings = context.Task.Settings;
        var expName = context.Task.CharacterName.Trim();

        var rendered = BuildSovitsConfig(context.Install, context.Task, context.Gpu, version, out var batchSize);
        WarnIfSaveEveryAdjusted(context, StageSovits, settings.SovitsSaveEveryEpoch, settings.SovitsTotalEpoch);

        var tempConfig = Path.Combine(context.Install.TempDir, "gsvtrainer_s2.json");
        await File.WriteAllTextAsync(tempConfig, rendered, cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(Path.Combine(context.Install.ExpRoot, expName, $"logs_s2_{version.Id}"));

        context.Log($"[{StageSovits}] 版本 {version.Id}，batch {batchSize}，轮数 {settings.SovitsTotalEpoch}");
        context.Report(StageSovits, "正在启动 SoVITS 训练", 0.01);

        var exitCode = await ExecAsync(
            context,
            ["-s", version.S2TrainScript, "--config", tempConfig],
            environment,
            line => ReportEpoch(context, StageSovits, line, settings.SovitsTotalEpoch),
            cancellationToken).ConfigureAwait(false);

        EnsureCancelled(cancellationToken);
        if (exitCode != 0)
        {
            throw new PipelineStageException(StageSovits, $"训练进程退出码 {exitCode}。");
        }

        context.Report(StageSovits, "SoVITS 训练完成", 1);
    }

    private static async Task RunGptAsync(
        PipelineContext context,
        Dictionary<string, string> environment,
        GsvVersion version,
        CancellationToken cancellationToken)
    {
        var settings = context.Task.Settings;
        var expName = context.Task.CharacterName.Trim();

        var rendered = BuildGptConfig(context.Install, context.Task, context.Gpu, version, out var batchSize);
        WarnIfSaveEveryAdjusted(context, StageGpt, settings.GptSaveEveryEpoch, settings.GptTotalEpoch);

        // 原版 WebUI 把 GPT 小模型写到 GPT_weights_<版本>；用绝对路径显式指定，
        // 不依赖子进程的当前目录，也不会写到别处去。
        var gptWeightDirectory = ResolveGptWeightDirectory(context.Install, version);
        Directory.CreateDirectory(gptWeightDirectory);
        var weightsBefore = Directory.EnumerateFiles(gptWeightDirectory, $"{expName}-e*.ckpt")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var tempConfig = Path.Combine(context.Install.TempDir, "gsvtrainer_s1.yaml");
        await File.WriteAllTextAsync(tempConfig, rendered, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        Directory.CreateDirectory(Path.Combine(context.Install.ExpRoot, expName, $"logs_s1_{version.Id}"));

        var gptEnvironment = GsvEnvironment.Merge(
            environment,
            [
                new KeyValuePair<string, string>("_CUDA_VISIBLE_DEVICES", settings.GpuNumbers.Replace("-", ",", StringComparison.Ordinal)),
                new KeyValuePair<string, string>("hz", "25hz"),
            ]);

        context.Log($"[{StageGpt}] 版本 {version.Id}，batch {batchSize}，轮数 {settings.GptTotalEpoch}");
        context.Log($"[{StageGpt}] GPT 权重保存目录：{gptWeightDirectory}");
        context.Report(StageGpt, "正在启动 GPT 训练", 0.01);

        var exitCode = await ExecAsync(
            context,
            ["-s", "GPT_SoVITS/s1_train.py", "--config_file", tempConfig],
            gptEnvironment,
            line => ReportEpoch(context, StageGpt, line, settings.GptTotalEpoch),
            cancellationToken).ConfigureAwait(false);

        EnsureCancelled(cancellationToken);
        if (exitCode != 0)
        {
            throw new PipelineStageException(StageGpt, $"训练进程退出码 {exitCode}。");
        }

        VerifyGptWeightsSaved(context, version, expName, weightsBefore);
        context.Report(StageGpt, "GPT 训练完成", 1);
    }

    /// <summary>GPT 训练进程退出后，核对默认权重目录里是否真的出现了模型。</summary>
    /// <param name="context">运行上下文。</param>
    /// <param name="version">模型版本。</param>
    /// <param name="expName">实验名，也就是权重文件名前缀。</param>
    /// <param name="weightsBefore">开始训练前目录里已有的 <c>&lt;实验名&gt;-e*.ckpt</c> 快照。</param>
    /// <exception cref="PipelineStageException">
    /// 勾选了「导出小模型」但训练结束后默认目录里没有任何 GPT 权重时抛出，避免任务静默显示为已完成。
    /// </exception>
    private static void VerifyGptWeightsSaved(
        PipelineContext context,
        GsvVersion version,
        string expName,
        HashSet<string> weightsBefore)
    {
        if (!context.Task.Settings.GptSaveEveryWeights)
        {
            context.Log($"[{StageGpt}] 未勾选「导出小模型」，按设置不会向 GPT_weights 写入权重。");
            return;
        }

        var directory = ResolveGptWeightDirectory(context.Install, version);
        var totalEpoch = context.Task.Settings.GptTotalEpoch;
        var saveEvery = EffectiveSaveEvery(context.Task.Settings.GptSaveEveryEpoch, totalEpoch);
        var lastEpoch = LastGptSaveEpoch(saveEvery, totalEpoch);
        var expected = Path.Combine(directory, $"{expName}-e{lastEpoch}.ckpt");

        var fresh = Directory.EnumerateFiles(directory, $"{expName}-e*.ckpt")
            .Where(path => !weightsBefore.Contains(path))
            .OrderByDescending(File.GetLastWriteTime)
            .ToList();

        var actual = fresh.FirstOrDefault() ?? (File.Exists(expected) ? expected : null);
        if (actual is null)
        {
            throw new PipelineStageException(
                StageGpt,
                $"训练进程已正常结束，但默认目录里没有生成 GPT 权重：{expected}。"
                + $"当前设置：总轮数 {totalEpoch}、保存频率 {saveEvery}、导出小模型 开。"
                + "请检查 GPT_weights 目录的写入权限，以及训练脚本是否真的走到了保存轮次。");
        }

        context.Log($"[{StageGpt}] GPT 权重已保存：{actual}");
    }

    /// <summary>保存频率被收窄时在日志里说明原因，避免用户以为模型丢了。</summary>
    private static void WarnIfSaveEveryAdjusted(PipelineContext context, string stage, int requested, int totalEpoch)
    {
        var effective = EffectiveSaveEvery(requested, totalEpoch);
        if (effective == requested)
        {
            return;
        }

        context.Log(
            $"[{stage}] 提示：保存频率 {requested} 大于总训练轮数 {totalEpoch}，已收为 {effective}；"
            + "否则训练期间不会保存任何模型。");
    }

    /// <summary>并发启动每个 GPU 一个进程，并等待全部结束。</summary>
    private static async Task RunPartsAsync(
        PipelineContext context,
        Dictionary<string, string> environment,
        string[] gpuParts,
        string script,
        Func<int, Dictionary<string, string>> partEnvironment,
        CancellationToken cancellationToken)
    {
        var runs = new List<Task<int>>();
        for (var part = 0; part < gpuParts.Length; part++)
        {
            var partIndex = part;
            var variables = GsvEnvironment.Merge(environment, partEnvironment(partIndex));
            variables["i_part"] = partIndex.ToString(CultureInfo.InvariantCulture);
            variables["all_parts"] = gpuParts.Length.ToString(CultureInfo.InvariantCulture);
            variables["_CUDA_VISIBLE_DEVICES"] = gpuParts[partIndex];

            context.Log($"[{script}] part {partIndex + 1}/{gpuParts.Length} → GPU {gpuParts[partIndex]}");
            runs.Add(ExecAsync(context, ["-s", script], variables, null, cancellationToken));
        }

        var exitCodes = await Task.WhenAll(runs).ConfigureAwait(false);
        EnsureCancelled(cancellationToken);

        var failed = exitCodes.FirstOrDefault(code => code != 0, 0);
        if (exitCodes.Any(code => code != 0))
        {
            throw new PipelineStageException(StageFormat, $"{script} 退出码 {failed}。");
        }
    }

    private static async Task<int> ExecAsync(
        PipelineContext context,
        IEnumerable<string> arguments,
        Dictionary<string, string> environment,
        Action<string>? onLine,
        CancellationToken cancellationToken) =>
        await ProcessRunner.RunAsync(
            context.Install.PythonExe,
            arguments,
            context.Install.Root,
            environment,
            line =>
            {
                context.Log(line);
                onLine?.Invoke(line);
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>把分片产物按 WebUI 的规则拼接成单个文件。</summary>
    private static void MergeParts(
        string expDirectory,
        string partPattern,
        int partCount,
        string destination,
        string? header)
    {
        var merged = new List<string>();
        if (header is not null)
        {
            merged.Add(header);
        }

        for (var part = 0; part < partCount; part++)
        {
            var partPath = Path.Combine(expDirectory, string.Format(CultureInfo.InvariantCulture, partPattern, part));
            if (!File.Exists(partPath))
            {
                continue;
            }

            var content = File.ReadAllText(partPath).Trim('\n');
            if (content.Length > 0)
            {
                merged.AddRange(content.Split('\n'));
            }

            File.Delete(partPath);
        }

        if (merged.Count == 0 || (header is not null && merged.Count == 1))
        {
            throw new PipelineStageException(StageFormat, $"分片产物为空，未能生成 {Path.GetFileName(destination)}。");
        }

        File.WriteAllText(destination, string.Join('\n', merged) + "\n");
    }

    private static void ReportEpoch(PipelineContext context, string stage, string line, int totalEpoch)
    {
        if (!TryEpoch(line, out var epoch))
        {
            return;
        }

        var withinEpoch = TryPercent(line, out var percent) ? percent : 0;
        var progress = totalEpoch <= 0 ? 0 : Math.Clamp((epoch + withinEpoch) / totalEpoch, 0, 0.99);
        context.Report(stage, $"第 {epoch + 1}/{totalEpoch} 轮", progress);
    }

    private static bool TryPercent(string line, out double percent)
    {
        percent = 0;
        var match = PercentPattern.Match(line);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var value))
        {
            return false;
        }

        percent = value / 100.0;
        return true;
    }

    private static bool TryEpoch(string line, out int epoch)
    {
        epoch = 0;
        var match = EpochPattern.Match(line);
        return match.Success && int.TryParse(match.Groups[1].Value, out epoch);
    }

    private static string Tail(string line)
    {
        var text = line.Trim();
        return text.Length <= 110 ? text : text[^110..];
    }

    private static Dictionary<string, string> Merge(Dictionary<string, string> source, params (string Key, string Value)[] pairs)
    {
        var merged = new Dictionary<string, string>(source, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in pairs)
        {
            merged[key] = value;
        }

        return merged;
    }

    private static bool HasContent(string path, int minimumLines = 0, int minimumBytes = 0)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var info = new FileInfo(path);
        if (minimumBytes > 0 && info.Length < minimumBytes)
        {
            return false;
        }

        if (minimumLines <= 0)
        {
            return true;
        }

        return File.ReadAllText(path).Trim('\n').Split('\n').Length >= minimumLines;
    }

    private static string TrimSeparators(string path) => path.TrimEnd('\\', '/');

    private static void EnsureCancelled(CancellationToken cancellationToken) =>
        cancellationToken.ThrowIfCancellationRequested();
}
