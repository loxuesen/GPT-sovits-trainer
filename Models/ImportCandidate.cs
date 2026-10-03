using System.IO;

namespace GsvTrainer.Models;

/// <summary>导入候选：一个待导入的权重文件，以及它要落到的目录。</summary>
public sealed class ImportCandidate : ObservableObject
{
    private bool _selected = true;
    private string _version;

    /// <summary>创建一个候选。</summary>
    /// <param name="sourcePath">源文件路径。</param>
    /// <param name="isGpt">是否为 GPT 权重（.ckpt）；否则是 SoVITS 权重（.pth）。</param>
    /// <param name="initialVersion">初选版本。</param>
    /// <param name="installRoot">GPT-SoVITS 安装根目录。</param>
    public ImportCandidate(string sourcePath, bool isGpt, string initialVersion, string installRoot)
    {
        SourcePath = sourcePath;
        IsGpt = isGpt;
        _version = initialVersion;
        InstallRoot = installRoot;
    }

    /// <summary>源文件路径。</summary>
    public string SourcePath { get; }

    /// <summary>是否为 GPT 权重。</summary>
    public bool IsGpt { get; }

    /// <summary>安装根目录。</summary>
    public string InstallRoot { get; }

    /// <summary>文件名，也就是导入后的模型名。</summary>
    public string FileName => Path.GetFileName(SourcePath);

    /// <summary>类型说明，由扩展名判定。</summary>
    public string KindText => IsGpt ? "GPT（.ckpt）" : "SoVITS（.pth）";

    /// <summary>文件大小。</summary>
    public long SizeBytes
    {
        get
        {
            try
            {
                return new FileInfo(SourcePath).Length;
            }
            catch (IOException)
            {
                return 0;
            }
        }
    }

    /// <summary>文件大小的可读文本。</summary>
    public string SizeText => SizeBytes >= 1024L * 1024 * 1024
        ? $"{SizeBytes / 1024.0 / 1024 / 1024:0.00} GB"
        : $"{SizeBytes / 1024.0 / 1024:0.0} MB";

    /// <summary>是否勾选导入。</summary>
    public bool Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    /// <summary>目标版本。</summary>
    public string Version
    {
        get => _version;
        set
        {
            if (Set(ref _version, value))
            {
                Raise(nameof(TargetFolder));
                Raise(nameof(TargetFolderName));
            }
        }
    }

    /// <summary>可选版本，供下拉框绑定。</summary>
    public IReadOnlyList<string> VersionChoices => AllVersions;

    /// <summary>将要写入的目录。</summary>
    public string TargetFolder
    {
        get
        {
            var version = GsvVersions.Get(Version);
            return Path.Combine(InstallRoot, IsGpt ? version.GptWeightRoot : version.SovitsWeightRoot);
        }
    }

    /// <summary>目标目录名，随版本变化，列表里只显示这一段。</summary>
    public string TargetFolderName => Path.GetFileName(TargetFolder);

    /// <summary>将要写入的完整路径。</summary>
    public string TargetPath => Path.Combine(TargetFolder, FileName);

    private static readonly string[] AllVersions = GsvVersions.All.Select(version => version.Id).ToArray();
}
