using System.IO;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>在磁盘上寻找可用的 GPT-SoVITS 安装目录。</summary>
public static class GsvLocator
{
    private const int MaxDepth = 3;

    private static readonly HashSet<string> ExcludedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "PerfLogs", "Recovery",
        "$Recycle.Bin", "System Volume Information", "$WinREAgent", "MSOCache", "AppData",
        "node_modules", ".git", ".vs", ".cache", "packages", "Installer", "assembly", "WinSxS",
    };

    /// <summary>读取上次记录的安装目录并校验。</summary>
    /// <returns>校验通过的安装目录；未记录或已失效时为 <see langword="null"/>。</returns>
    public static GsvInstallation? Locate()
    {
        var state = SettingsStore.Load();
        return FromPath(state.GsvRoot);
    }

    /// <summary>把任意路径转成一个校验通过的安装目录。</summary>
    /// <param name="path">用户选择或配置里记录的目录。</param>
    /// <returns>校验通过的安装目录；不满足条件时为 <see langword="null"/>。</returns>
    public static GsvInstallation? FromPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path.Trim().Trim('"'));
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }

        return GsvInstallation.TryValidate(full, out _) ? new GsvInstallation { Root = full } : null;
    }

    /// <summary>扫描所有固定磁盘，找出名字里带 <c>sovits</c> 且校验通过的目录。</summary>
    /// <param name="progress">每进入一个目录时报告一次，供界面显示扫描进度。</param>
    /// <param name="cancellationToken">用于中断扫描。</param>
    /// <returns>找到的安装目录，按路径排序。</returns>
    public static IReadOnlyList<string> Discover(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var found = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<(string Path, int Depth)>();

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
            {
                continue;
            }

            pending.Enqueue((drive.RootDirectory.FullName, 0));
        }

        while (pending.Count > 0 && !cancellationToken.IsCancellationRequested)
        {
            var (path, depth) = pending.Dequeue();
            if (!visited.Add(path))
            {
                continue;
            }

            progress?.Report(path);

            if (depth >= MaxDepth)
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(path);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (name.Length == 0 || ExcludedDirectoryNames.Contains(name) || name.StartsWith('.'))
                {
                    continue;
                }

                if (!name.Contains("sovits", StringComparison.OrdinalIgnoreCase))
                {
                    pending.Enqueue((child, depth + 1));
                    continue;
                }

                if (GsvInstallation.TryValidate(child, out _))
                {
                    found.Add(child);
                }
            }
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }
}
