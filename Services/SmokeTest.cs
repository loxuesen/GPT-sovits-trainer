using System.IO;
using System.Text;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>
/// 用一段临时生成的音频真正跑一遍流水线，验证环境变量契约、工作目录、中文路径与训练配置。
/// </summary>
/// <remarks>
/// <c>GSVTrainer.exe --smoke</c> 只跑 1A 训练集格式化；
/// <c>GSVTrainer.exe --smoke-all</c> 再多跑 SoVITS 与 GPT 各一轮训练。
/// 两种模式都会在结束时清理实验目录、临时音频与产出的权重。
/// </remarks>
public static class SmokeTest
{
    private const string ExperimentName = "__gsvtrainer_smoke__";
    private const int SampleCount = 12;

    /// <summary>执行冒烟测试并写出报告。</summary>
    /// <param name="reportPath">报告输出路径。</param>
    /// <param name="includeTraining">是否连 SoVITS 与 GPT 训练一起跑。</param>
    /// <returns>报告的完整文本。</returns>
    public static async Task<string> RunAsync(string reportPath, bool includeTraining)
    {
        var report = new StringBuilder();
        var tail = new Queue<string>();
        var progressLog = new List<string>();
        void Line(string text = "") => report.Append(text).Append('\n');

        Line("=== GPT-SoVITS 流水线冒烟测试 ===");
        Line($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Line($"范围：{(includeTraining ? "1A + SoVITS 训练 + GPT 训练" : "仅 1A 训练集格式化")}");
        Line();

        var install = GsvLocator.Locate();
        if (install is null)
        {
            Line("失败：设置里没有记录有效的 GPT-SoVITS 目录。");
            return await FlushAsync(report, reportPath).ConfigureAwait(false);
        }

        GsvEnvironment.EnsureLayout(install);
        var gpu = await GpuDetector.ProbeAsync(install, CancellationToken.None).ConfigureAwait(false);
        var version = GsvVersions.Get(GsvVersions.DefaultId);

        var scratch = Path.Combine(install.TempDir, "gsvtrainer-smoke");
        var audioDirectory = Path.Combine(scratch, "smoke_audio");
        var experimentDirectory = Path.Combine(install.ExpRoot, ExperimentName);

        var weightsBefore = SnapshotWeights(install, version);

        try
        {
            TryDeleteDirectory(scratch);
            TryDeleteDirectory(experimentDirectory);
            Directory.CreateDirectory(audioDirectory);

            var listLines = new List<string>();
            for (var index = 0; index < SampleCount; index++)
            {
                var wavPath = Path.Combine(audioDirectory, $"smoke_{index:00}.wav");
                WriteSineWav(wavPath, seconds: 3.5, frequency: 170 + (index * 15));
                listLines.Add($"{wavPath}|smoke|zh|这是第{index + 1}段用于自检的语音。");
            }

            var listPath = Path.Combine(scratch, "smoke_audio.list");
            await File.WriteAllTextAsync(listPath, string.Join('\n', listLines) + "\n", new UTF8Encoding(false))
                .ConfigureAwait(false);

            Line($"[准备] 音频目录：{audioDirectory}（{SampleCount} 个 3.5 秒 32kHz 单声道片段）");
            Line($"[准备] 标注文件：{listPath}");
            Line($"[准备] 实验目录：{experimentDirectory}");
            Line($"[准备] 版本：{version.Id}　GPU：{(gpu.GpuNumbers.Length > 0 ? gpu.GpuNumbers : "(无，走 CPU)")}　半精度：{(gpu.IsHalf ? "开" : "关")}");
            Line();

            var task = new TrainingTask
            {
                CharacterName = ExperimentName,
                AudioDir = audioDirectory,
                Settings = new PipelineSettings
                {
                    Version = version.Id,
                    GpuNumbers = gpu.GpuNumbers.Length > 0 ? gpu.GpuNumbers : "0",
                    AsrOutputDir = scratch,
                    SkipFinishedSteps = false,

                    // 自检用小批次单轮，能在几分钟内真正产出权重文件。
                    SovitsBatchSize = 2,
                    SovitsTotalEpoch = 1,
                    SovitsSaveEveryEpoch = 1,
                    GptBatchSize = 2,
                    GptTotalEpoch = 1,
                    GptSaveEveryEpoch = 1,
                },
            };

            var context = new PipelineContext
            {
                Install = install,
                Task = task,
                Gpu = gpu,
                Log = line =>
                {
                    tail.Enqueue(line);
                    while (tail.Count > 30)
                    {
                        tail.Dequeue();
                    }
                },
                Report = (stage, detail, progress) => progressLog.Add($"{stage} {progress:P0} {detail}"),
            };

            var stages = includeTraining
                ? new[] { GsvPipeline.StageFormat, GsvPipeline.StageSovits, GsvPipeline.StageGpt }
                : [GsvPipeline.StageFormat];

            var anyFailed = false;
            GsvPipeline.Validate(task, install);

            foreach (var stage in stages)
            {
                Line($"[执行] {stage}");
                var started = DateTime.Now;
                try
                {
                    await GsvPipeline.RunStageAsync(context, stage, CancellationToken.None).ConfigureAwait(false);
                    Line($"        完成，耗时 {(DateTime.Now - started).TotalSeconds:0.0} 秒");
                }
                catch (Exception exception)
                {
                    anyFailed = true;
                    Line($"        失败（{(DateTime.Now - started).TotalSeconds:0.0} 秒）：{exception.Message}");
                    Line();
                    Line("[输出] 最后 30 行子进程输出");
                    foreach (var line in tail)
                    {
                        Line($"        {line}");
                    }

                    break;
                }
            }

            Line();
            Line("[校验] 1A 产物");
            CheckFile(Line, "2-name2text.txt", Path.Combine(experimentDirectory, "2-name2text.txt"), 10);
            CheckFile(Line, "6-name2semantic.tsv", Path.Combine(experimentDirectory, "6-name2semantic.tsv"), 31);
            CheckDirectory(Line, "3-bert", Path.Combine(experimentDirectory, "3-bert"), SampleCount);
            CheckDirectory(Line, "4-cnhubert", Path.Combine(experimentDirectory, "4-cnhubert"), SampleCount);
            CheckDirectory(Line, "5-wav32k", Path.Combine(experimentDirectory, "5-wav32k"), SampleCount);

            if (includeTraining)
            {
                Line();
                Line("[校验] 训练产物（与运行前对比，只统计新增文件）");
                var weightsAfter = SnapshotWeights(install, version);
                var created = weightsAfter.Except(weightsBefore).OrderBy(path => path).ToList();

                foreach (var path in created)
                {
                    var size = new FileInfo(path).Length / (1024.0 * 1024.0);
                    Line($"        新增 {size,8:0.0} MB  {Path.GetRelativePath(install.Root, path)}");
                }

                var sovits = created.Count(p => p.EndsWith(".pth", StringComparison.OrdinalIgnoreCase));
                var gpt = created.Count(p => p.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase));
                Line($"        SoVITS 权重 {sovits} 个，GPT 权重 {gpt} 个 → {(sovits > 0 && gpt > 0 ? "通过" : "失败")}");
                Line($"        落盘目录：{version.SovitsWeightRoot} / {version.GptWeightRoot}");

                if (sovits == 0 || gpt == 0)
                {
                    anyFailed = true;
                }
            }

            if (progressLog.Count > 0)
            {
                Line();
                Line($"[进度上报] 共 {progressLog.Count} 次，最后 3 次：");
                foreach (var entry in progressLog.TakeLast(3))
                {
                    Line($"        {entry}");
                }
            }

            Line();
            Line("[输出] 最后 30 行子进程输出");
            foreach (var line in tail)
            {
                Line($"        {line}");
            }

            Line();
            Line(anyFailed ? "=== 冒烟测试失败 ===" : "=== 冒烟测试通过 ===");
        }
        finally
        {
            TryDeleteDirectory(scratch);
            TryDeleteDirectory(experimentDirectory);
            CleanupWeights(install, version, weightsBefore);
        }

        return await FlushAsync(report, reportPath).ConfigureAwait(false);
    }

    /// <summary>解一个压缩包并列出里面认出来的模型，用于验证压缩包导入。</summary>
    /// <param name="archivePath">压缩包路径。</param>
    /// <param name="reportPath">报告输出路径。</param>
    /// <returns>报告的完整文本。</returns>
    /// <remarks>用 <c>GSVTrainer.exe --archive "压缩包"</c> 运行。</remarks>
    public static async Task<string> RunArchiveProbeAsync(string archivePath, string reportPath)
    {
        var report = new StringBuilder();
        void Line(string text = "") => report.Append(text).Append('\n');

        Line("=== 压缩包导入解析测试 ===");
        Line($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Line($"压缩包：{archivePath}");
        Line($"识别为压缩包：{ArchiveExtractor.IsArchive(archivePath)}");
        Line();

        if (!File.Exists(archivePath))
        {
            Line("失败：文件不存在。");
            return await FlushAsync(report, reportPath).ConfigureAwait(false);
        }

        var extractRoot = Path.Combine(Path.GetTempPath(), "GSVTrainer", "probe-" + DateTime.Now.ToString("HHmmssfff"));

        try
        {
            var started = DateTime.Now;
            var files = await ArchiveExtractor.ExtractAsync(archivePath, extractRoot, CancellationToken.None)
                .ConfigureAwait(false);
            Line($"解压出 {files.Count} 个文件，耗时 {(DateTime.Now - started).TotalSeconds:0.0} 秒");
            Line();

            var models = files
                .Where(file => file.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase)
                               || file.EndsWith(".pth", StringComparison.OrdinalIgnoreCase))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToList();

            Line($"其中模型文件 {models.Count} 个：");
            foreach (var model in models)
            {
                var isGpt = model.EndsWith(".ckpt", StringComparison.OrdinalIgnoreCase);
                var relative = Path.GetRelativePath(extractRoot, model);
                var version = ModelInspector.GuessVersionFromPath(relative, GsvVersions.DefaultId);
                var target = Path.Combine(
                    GsvVersions.Get(version).GptWeightRoot,
                    Path.GetFileName(model));
                var folder = isGpt ? GsvVersions.Get(version).GptWeightRoot : GsvVersions.Get(version).SovitsWeightRoot;
                var size = new FileInfo(model).Length / 1024.0;

                Line($"  {Path.GetFileName(model),-34} {(isGpt ? "GPT   " : "SoVITS")}  "
                     + $"版本={version,-11} 目录={folder,-26} {size:0.0} KB");
                _ = target;
            }

            Line();
            Line("=== 通过 ===");
        }
        catch (Exception exception)
        {
            Line($"失败（{exception.GetType().Name}）：{exception.Message}");
        }
        finally
        {
            TryDeleteDirectory(extractRoot);
        }

        return await FlushAsync(report, reportPath).ConfigureAwait(false);
    }

    /// <summary>只跑语音识别阶段，用来确认 ASR 在本机是否可用。</summary>
    /// <param name="audioDir">已切好的语音片段目录。</param>
    /// <param name="reportPath">报告输出路径。</param>
    /// <returns>报告的完整文本。</returns>
    /// <remarks>用 <c>GSVTrainer.exe --asr "音频目录"</c> 运行。</remarks>
    public static async Task<string> RunAsrOnlyAsync(string audioDir, string reportPath)
    {
        var report = new StringBuilder();
        var tail = new Queue<string>();
        void Line(string text = "") => report.Append(text).Append('\n');

        Line("=== GPT-SoVITS 语音识别阶段测试 ===");
        Line($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Line($"音频目录：{audioDir}");
        Line();

        var install = GsvLocator.Locate();
        if (install is null)
        {
            Line("失败：设置里没有记录有效的 GPT-SoVITS 目录。");
            return await FlushAsync(report, reportPath).ConfigureAwait(false);
        }

        if (!Directory.Exists(audioDir))
        {
            Line("失败：音频目录不存在。");
            return await FlushAsync(report, reportPath).ConfigureAwait(false);
        }

        GsvEnvironment.EnsureLayout(install);
        var gpu = await GpuDetector.ProbeAsync(install, CancellationToken.None).ConfigureAwait(false);

        var scratch = Path.Combine(install.TempDir, "gsvtrainer-asr-test");
        TryDeleteDirectory(scratch);
        Directory.CreateDirectory(scratch);

        var task = new TrainingTask
        {
            CharacterName = "__asr_probe__",
            AudioDir = audioDir,
            Settings = new PipelineSettings
            {
                Version = GsvVersions.DefaultId,
                GpuNumbers = gpu.GpuNumbers.Length > 0 ? gpu.GpuNumbers : "0",
                AsrOutputDir = scratch,
            },
        };

        var context = new PipelineContext
        {
            Install = install,
            Task = task,
            Gpu = gpu,
            Log = line =>
            {
                tail.Enqueue(line);
                while (tail.Count > 25)
                {
                    tail.Dequeue();
                }
            },
            Report = (_, _, _) => { },
        };

        var started = DateTime.Now;
        var failed = false;
        try
        {
            GsvPipeline.Validate(task, install);
            await GsvPipeline.RunStageAsync(context, GsvPipeline.StageAsr, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failed = true;
            Line($"失败：{exception.Message}");
        }

        Line($"耗时：{(DateTime.Now - started).TotalSeconds:0.0} 秒");
        Line();
        Line("[产物]");

        var listPath = GsvPipeline.ResolveListPath(install, task.Settings, audioDir);
        if (File.Exists(listPath))
        {
            var lines = File.ReadAllLines(listPath);
            var wellFormed = lines.Count(line => line.Split('|').Length == 4);
            Line($"        {Path.GetFileName(listPath)}：{lines.Length} 行，四段式合法 {wellFormed} 行");
        }
        else
        {
            failed = true;
            Line("        标注文件未生成");
        }

        Line();
        Line("[输出] 最后 25 行");
        foreach (var line in tail)
        {
            Line($"        {line}");
        }

        Line();
        Line(failed ? "=== 失败 ===" : "=== 通过 ===");

        TryDeleteDirectory(scratch);
        return await FlushAsync(report, reportPath).ConfigureAwait(false);
    }

    private static HashSet<string> SnapshotWeights(GsvInstallation install, GsvVersion version)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { version.SovitsWeightRoot, version.GptWeightRoot })
        {
            var directory = Path.Combine(install.Root, root);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.GetFiles(directory))
            {
                if (Path.GetFileName(file).Contains(ExperimentName, StringComparison.Ordinal))
                {
                    found.Add(file);
                }
            }
        }

        return found;
    }

    private static void CleanupWeights(GsvInstallation install, GsvVersion version, HashSet<string> before)
    {
        var after = SnapshotWeights(install, version);

        foreach (var file in after.Except(before))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }

        // 运行前就存在的同名残留也一并清掉，避免污染用户目录。
        foreach (var file in before)
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void CheckFile(Action<string> line, string label, string path, long minimumBytes)
    {
        var exists = File.Exists(path);
        var size = exists ? new FileInfo(path).Length : 0;
        line($"        {label,-22} {(exists && size >= minimumBytes ? "通过" : "失败")}  {size} 字节");
    }

    private static void CheckDirectory(Action<string> line, string label, string path, int minimumFiles)
    {
        var count = Directory.Exists(path) ? Directory.GetFiles(path).Length : 0;
        line($"        {label,-22} {(count >= minimumFiles ? "通过" : "失败")}  {count} 个文件");
    }

    private static void WriteSineWav(string path, double seconds, double frequency, int sampleRate = 32000)
    {
        var sampleCount = (int)(seconds * sampleRate);
        var dataBytes = sampleCount * 2;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);

        writer.Write("RIFF"u8.ToArray());
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(dataBytes);

        for (var index = 0; index < sampleCount; index++)
        {
            var t = (double)index / sampleRate;
            var envelope = 0.6 + (0.4 * Math.Sin(2 * Math.PI * 3 * t));
            var value = Math.Sin(2 * Math.PI * frequency * t) * envelope;
            writer.Write((short)(value * 12000));
        }
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task<string> FlushAsync(StringBuilder report, string reportPath)
    {
        var text = report.ToString();
        var directory = Path.GetDirectoryName(Path.GetFullPath(reportPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(reportPath, text, new UTF8Encoding(false)).ConfigureAwait(false);
        return text;
    }
}
