using System.IO;
using System.Text;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>为 GPT-SoVITS 子进程准备目录布局与运行环境。</summary>
public static class GsvEnvironment
{
    /// <summary>写入 <c>users.pth</c> 的模块搜索路径，顺序与 <c>webui.py</c> 一致。</summary>
    private static readonly string[] PthEntries =
    [
        "",
        "GPT_SoVITS/BigVGAN",
        "tools",
        "tools/asr",
        "GPT_SoVITS",
        "tools/uvr5",
    ];

    /// <summary>创建缺失的目录，并保证 <c>users.pth</c> 指向当前安装目录。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <remarks>
    /// 整合包的 <c>python39._pth</c> 启用了 <c>import site</c>，脚本又用 <c>-s</c> 启动，
    /// 因此 <c>&lt;root&gt;/runtime/Lib/site-packages/users.pth</c> 是子进程能找到
    /// <c>tools</c> 与 <c>GPT_SoVITS</c> 的唯一途径。内容与安装目录不符时必须重写。
    /// </remarks>
    public static void EnsureLayout(GsvInstallation install)
    {
        Directory.CreateDirectory(install.TempDir);
        Directory.CreateDirectory(install.ExpRoot);
        Directory.CreateDirectory(Path.Combine(install.Root, "output", "asr_opt"));
        Directory.CreateDirectory(install.AsrModelsDir);

        var expected = BuildPthContent(install.Root);
        var pthPath = Path.Combine(install.SitePackages, "users.pth");

        try
        {
            Directory.CreateDirectory(install.SitePackages);
            if (!File.Exists(pthPath) || File.ReadAllText(pthPath, Encoding.UTF8) != expected)
            {
                File.WriteAllText(pthPath, expected, new UTF8Encoding(false));
            }
        }
        catch (IOException)
        {
            // 安装目录只读时保持原状，后续 Python 启动失败会给出更明确的报错。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>构造所有阶段共用的子进程环境变量。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="version">当前模型版本，写入 <c>version</c> 供文本前端分支使用。</param>
    /// <returns>需要覆盖或新增的环境变量。</returns>
    public static Dictionary<string, string> BuildBaseEnvironment(GsvInstallation install, GsvVersion version) => new()
    {
        // 让 Python 以 UTF-8 输出，否则重定向后中文日志会按 GBK 输出成乱码。
        ["PYTHONUTF8"] = "1",
        ["PYTHONIOENCODING"] = "utf-8",
        // 关闭块缓冲，日志才能实时到达界面。
        ["PYTHONUNBUFFERED"] = "1",
        ["TEMP"] = install.TempDir,
        ["TMP"] = install.TempDir,
        ["KMP_DUPLICATE_LIB_OK"] = "TRUE",
        ["no_proxy"] = "localhost, 127.0.0.1, ::1",
        ["all_proxy"] = string.Empty,
        ["language"] = "zh_CN",
        ["version"] = version.Id,
    };

    /// <summary>把一批环境变量合并进基础环境。</summary>
    /// <param name="baseEnvironment">基础环境。</param>
    /// <param name="overrides">要覆盖的键值。</param>
    /// <returns>合并后的新字典。</returns>
    public static Dictionary<string, string> Merge(
        Dictionary<string, string> baseEnvironment,
        IEnumerable<KeyValuePair<string, string>> overrides)
    {
        var merged = new Dictionary<string, string>(baseEnvironment, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in overrides)
        {
            merged[pair.Key] = pair.Value;
        }

        return merged;
    }

    private static string BuildPthContent(string root)
    {
        var builder = new StringBuilder();
        foreach (var entry in PthEntries)
        {
            builder.Append(entry.Length == 0 ? root : $"{root}/{entry}").Append('\n');
        }

        return builder.ToString();
    }
}
