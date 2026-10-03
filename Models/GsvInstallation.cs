using System.IO;

namespace GsvTrainer.Models;

/// <summary>一个已通过校验的 GPT-SoVITS 安装目录。</summary>
public sealed class GsvInstallation
{
    private static readonly string[] RequiredRelativeFiles =
    [
        "webui.py",
        "config.py",
        "GPT_SoVITS/s2_train.py",
        "GPT_SoVITS/s1_train.py",
        "GPT_SoVITS/s2_train_v3_lora.py",
        "GPT_SoVITS/prepare_datasets/1-get-text.py",
        "GPT_SoVITS/prepare_datasets/2-get-hubert-wav32k.py",
        "GPT_SoVITS/prepare_datasets/2-get-sv.py",
        "GPT_SoVITS/prepare_datasets/3-get-semantic.py",
        "tools/asr/fasterwhisper_asr.py",
        "runtime/python.exe",
    ];

    /// <summary>安装根目录，所有子进程都以它为工作目录。</summary>
    public required string Root { get; init; }

    /// <summary>整合包自带的 Python 解释器。</summary>
    public string PythonExe => Path.Combine(Root, "runtime", "python.exe");

    /// <summary>GPT-SoVITS 使用的临时目录，子进程的 <c>TEMP</c> 指向它。</summary>
    public string TempDir => Path.Combine(Root, "TEMP");

    /// <summary>训练实验目录 <c>logs</c>。</summary>
    public string ExpRoot => Path.Combine(Root, "logs");

    /// <summary>整合包 Python 的 site-packages，<c>users.pth</c> 必须存放在这里。</summary>
    public string SitePackages => Path.Combine(Root, "runtime", "Lib", "site-packages");

    /// <summary>Faster-Whisper 模型的落地目录。</summary>
    public string AsrModelsDir => Path.Combine(Root, "tools", "asr", "models");

    /// <summary>把相对路径按安装根目录解析；已是绝对路径时原样返回。</summary>
    /// <param name="path">用户填写的路径，可能为空。</param>
    /// <returns>绝对路径；<paramref name="path"/> 为空时返回根目录。</returns>
    public string Resolve(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Root;
        }

        var trimmed = path.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        return Path.IsPathRooted(trimmed) ? Path.GetFullPath(trimmed) : Path.GetFullPath(Path.Combine(Root, trimmed));
    }

    /// <summary>校验一个目录是否是完整可用的 GPT-SoVITS 整合包。</summary>
    /// <param name="root">待校验的目录。</param>
    /// <param name="reason">校验失败的原因，成功时为空。</param>
    /// <returns>目录同时包含全部关键文件时为 <see langword="true"/>。</returns>
    public static bool TryValidate(string? root, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            reason = "目录不存在";
            return false;
        }

        var missing = RequiredRelativeFiles
            .Where(relative => !File.Exists(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar))))
            .ToList();

        if (missing.Count == 0)
        {
            return true;
        }

        reason = missing.Count <= 3
            ? "缺少 " + string.Join("、", missing)
            : $"缺少 {missing.Count} 个关键文件（例如 {missing[0]}）";
        return false;
    }
}
