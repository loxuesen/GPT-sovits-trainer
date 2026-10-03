using System.IO;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace GsvTrainer.Services;

/// <summary>压缩包识别与解压，支持 zip / 7z / rar / tar / tar.gz 以及裸 gz。</summary>
public static class ArchiveExtractor
{
    /// <summary>可以当作压缩包处理的扩展名，长的在前以便正确匹配。</summary>
    public static readonly string[] Extensions =
        [".tar.gz", ".tgz", ".tar.bz2", ".tar.xz", ".zip", ".7z", ".rar", ".tar", ".gz"];

    /// <summary>判断一个路径是否是受支持的压缩包。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>扩展名受支持时为 <see langword="true"/>。</returns>
    public static bool IsArchive(string path) =>
        Extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>用于文件对话框的过滤器。</summary>
    public static string FileDialogFilter =>
        "压缩包 (*.zip;*.7z;*.rar;*.tar;*.tar.gz;*.tgz)|*.zip;*.7z;*.rar;*.tar;*.tar.gz;*.tgz|所有文件 (*.*)|*.*";

    /// <summary>把压缩包解到一个目录。</summary>
    /// <param name="archivePath">压缩包路径。</param>
    /// <param name="destination">解压目标目录，会被创建。</param>
    /// <param name="cancellationToken">用于取消。</param>
    /// <returns>解压出来的全部文件路径。</returns>
    /// <exception cref="InvalidOperationException">压缩包内含有越出目标目录的路径。</exception>
    /// <remarks>
    /// 逐条校验解压路径，挡掉 zip-slip（形如 <c>../../x</c> 或绝对路径的条目）。
    /// 压缩包来自外部，这一步不能省。
    /// </remarks>
    public static async Task<IReadOnlyList<string>> ExtractAsync(
        string archivePath,
        string destination,
        CancellationToken cancellationToken)
    {
        return await Task.Run(
            () =>
            {
                Directory.CreateDirectory(destination);
                var destinationRoot = Path.GetFullPath(destination)
                                      + Path.DirectorySeparatorChar;

                if (IsBareGZip(archivePath))
                {
                    ExtractBareGZip(archivePath, destination, destinationRoot);
                }
                else
                {
                    using var archive = ArchiveFactory.OpenArchive(archivePath, new ReaderOptions());
                    foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
                    {
                        var relative = entry.Key ?? string.Empty;
                        var target = ResolveWithin(destination, destinationRoot, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                        // 逐条自己拷而不是用 WriteToDirectory，才能先校验解压路径。
                        using var input = entry.OpenEntryStream();
                        using var output = File.Create(target);
                        input.CopyTo(output);
                    }
                }

                return (IReadOnlyList<string>)Directory
                    .EnumerateFiles(destination, "*", SearchOption.AllDirectories)
                    .ToList();
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static bool IsBareGZip(string path) =>
        path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
        && !path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
        && !path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);

    /// <summary>处理单个文件的 .gz（例如 model.pth.gz），SharpCompress 的归档接口不覆盖它。</summary>
    private static void ExtractBareGZip(string archivePath, string destination, string destinationRoot)
    {
        var innerName = Path.GetFileNameWithoutExtension(archivePath);
        if (innerName.Length == 0)
        {
            innerName = "extracted";
        }

        var target = ResolveWithin(destination, destinationRoot, innerName);
        using var source = File.OpenRead(archivePath);
        using var gzip = new System.IO.Compression.GZipStream(source, System.IO.Compression.CompressionMode.Decompress);
        using var output = File.Create(target);
        gzip.CopyTo(output);
    }

    private static string ResolveWithin(string destination, string destinationRoot, string relative)
    {
        var target = Path.GetFullPath(Path.Combine(destination, relative));
        if (!target.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"压缩包内含有越出目标目录的路径：{relative}");
        }

        return target;
    }
}
