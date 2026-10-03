using System.IO;
using System.Text;
using System.Text.Json;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>同名实验目录的现状，用于决定复用还是重建。</summary>
public sealed record ExperimentSnapshot
{
    /// <summary>实验名。</summary>
    public required string Name { get; init; }

    /// <summary>实验目录的绝对路径。</summary>
    public required string Directory { get; init; }

    /// <summary>目录是否已存在。</summary>
    public bool Exists { get; init; }

    /// <summary>是否由本流水线创建过（以标记文件为准）。</summary>
    public bool CreatedByPipeline { get; init; }

    /// <summary>目录创建时间。</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>目录内最新的活动时间，含标注文件。</summary>
    public DateTime NewestArtifact { get; init; }

    /// <summary>语音识别产出的标注文件路径。</summary>
    public string? ListPath { get; init; }

    /// <summary>标注文件里可用（四段式）的行数。</summary>
    public int ListEntries { get; init; }

    /// <summary>已经存在的训练中间产物名称。</summary>
    public IReadOnlyList<string> Artifacts { get; init; } = [];

    /// <summary>权重目录下是否已有同名的已训练模型。</summary>
    public bool HasTrainedWeights { get; init; }

    /// <summary>最近一次活动距今的天数。</summary>
    public double AgeDays => Math.Max(0, (DateTime.Now - NewestArtifact).TotalDays);

    /// <summary>标注文件是否可以直接拿来跑一键三连。</summary>
    public bool CanReuseList => ListEntries > 0;
}

/// <summary>检查实验目录现状，并维护「本流水线创建」的标记文件。</summary>
public static class ExperimentProbe
{
    /// <summary>标记文件名。</summary>
    /// <remarks>
    /// 放在实验目录里是安全的：GPT-SoVITS 的脚本不会枚举这个目录
    /// （<c>s1_train.py</c> 的 <c>listdir</c> 只作用于 ckpt 子目录，<c>utils.py</c> 用的是带正则的 glob），
    /// 而且该目录本来就会混有 <c>config.json</c>、<c>train.log</c>、tensorboard 事件等文件。
    /// </remarks>
    public const string MarkerFileName = "gsvtrainer.experiment.json";

    /// <summary>检查一个实验名的现状。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="settings">参数快照，用于推导标注文件位置与版本。</param>
    /// <param name="expName">实验名。</param>
    /// <param name="audioDir">语音片段目录。</param>
    /// <returns>现状快照。</returns>
    public static ExperimentSnapshot Inspect(
        GsvInstallation install,
        PipelineSettings settings,
        string expName,
        string audioDir)
    {
        var experimentDirectory = Path.Combine(install.ExpRoot, expName);
        var exists = Directory.Exists(experimentDirectory);
        var listPath = GsvPipeline.ResolveListPath(install, settings, audioDir);
        var listEntries = CountListEntries(listPath);

        var markerPath = Path.Combine(experimentDirectory, MarkerFileName);
        var createdByPipeline = File.Exists(markerPath);

        var createdAt = exists ? Directory.GetCreationTime(experimentDirectory) : DateTime.MinValue;
        var newest = createdAt;

        if (exists)
        {
            newest = Max(newest, Directory.GetLastWriteTime(experimentDirectory));
            try
            {
                foreach (var file in Directory.EnumerateFiles(experimentDirectory, "*", SearchOption.AllDirectories))
                {
                    newest = Max(newest, File.GetLastWriteTime(file));
                }
            }
            catch (IOException)
            {
                // 目录正在被别的进程写入时读不全，按已读到的部分判断即可。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        if (listEntries > 0)
        {
            newest = Max(newest, File.GetLastWriteTime(listPath));
        }

        var artifacts = new List<string>();
        foreach (var (label, relative) in KnownArtifacts)
        {
            var path = Path.Combine(experimentDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(path))
            {
                artifacts.Add($"{label}（{Directory.GetFiles(path).Length} 个文件）");
            }
            else if (File.Exists(path))
            {
                artifacts.Add(label);
            }
        }

        return new ExperimentSnapshot
        {
            Name = expName,
            Directory = experimentDirectory,
            Exists = exists,
            CreatedByPipeline = createdByPipeline,
            CreatedAt = createdAt,
            NewestArtifact = newest,
            ListPath = listPath,
            ListEntries = listEntries,
            Artifacts = artifacts,
            HasTrainedWeights = HasTrainedWeights(install, settings, expName),
        };
    }

    /// <summary>写入或刷新「本流水线创建」的标记。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="expName">实验名。</param>
    /// <param name="task">对应的任务，可为空。</param>
    public static void WriteMarker(GsvInstallation install, string expName, TrainingTask? task = null)
    {
        var experimentDirectory = Path.Combine(install.ExpRoot, expName);
        Directory.CreateDirectory(experimentDirectory);

        var payload = new
        {
            createdBy = "GSVTrainer",
            experiment = expName,
            character = task?.CharacterName,
            version = task?.Settings.Version,
            audioDir = task?.AudioDir,
            updatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
        };

        try
        {
            File.WriteAllText(
                Path.Combine(experimentDirectory, MarkerFileName),
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));
        }
        catch (IOException)
        {
            // 标记写不进去不影响训练，只是下次冲突时会被当成外部实验。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>删除实验目录与旧的标注文件。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="expName">实验名。</param>
    /// <param name="listPath">标注文件路径，可为空。</param>
    public static void Remove(GsvInstallation install, string expName, string? listPath)
    {
        TryDeleteDirectory(Path.Combine(install.ExpRoot, expName));

        if (listPath is null || !File.Exists(listPath))
        {
            return;
        }

        try
        {
            File.Delete(listPath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>实验目录里会被检查的训练产物。</summary>
    private static readonly (string Label, string Relative)[] KnownArtifacts =
    [
        ("文本标注 2-name2text", "2-name2text.txt"),
        ("BERT 特征 3-bert", "3-bert"),
        ("HuBERT 特征 4-cnhubert", "4-cnhubert"),
        ("32k 音频 5-wav32k", "5-wav32k"),
        ("语义 Token 6-name2semantic", "6-name2semantic.tsv"),
        ("说话人向量 7-sv_cn", "7-sv_cn"),
    ];

    private static int CountListEntries(string listPath)
    {
        if (!File.Exists(listPath))
        {
            return 0;
        }

        try
        {
            return File.ReadLines(listPath).Count(line => line.Split('|').Length == 4);
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static bool HasTrainedWeights(GsvInstallation install, PipelineSettings settings, string expName)
    {
        var version = GsvVersions.Get(settings.Version);

        foreach (var (root, extension) in new[]
                 {
                     (version.SovitsWeightRoot, ".pth"),
                     (version.GptWeightRoot, ".ckpt"),
                 })
        {
            var directory = Path.Combine(install.Root, root);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            try
            {
                if (Directory.EnumerateFiles(directory, "*" + extension)
                    .Any(file => Path.GetFileName(file).Contains(expName, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
            catch (IOException)
            {
            }
        }

        return false;
    }

    private static DateTime Max(DateTime left, DateTime right) => left >= right ? left : right;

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
}
