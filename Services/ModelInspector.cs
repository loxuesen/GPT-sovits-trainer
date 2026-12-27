using System.IO;
using System.Text;
using System.Text.Json;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>读取模型文件里记录的版本，用于导入时自动选中目标目录。</summary>
public static class ModelInspector
{
    private const string Marker = "@@GSVVER@@";
    private const string ScriptFileName = "gsvtrainer_inspect.py";

    /// <summary>探测一个 .ckpt / .pth 属于哪个版本。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="modelPath">模型文件路径。</param>
    /// <param name="cancellationToken">用于取消。</param>
    /// <returns>版本标识；无法判断时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// SoVITS 权重里存着 <c>config.model.version</c>；GPT 权重没有这个键，
    /// 但它的 <c>config.train.half_weights_save_dir</c> 以 <c>GPT_weights_v&lt;版本&gt;</c> 结尾，可以据此反推。
    /// </remarks>
    public static async Task<string?> DetectVersionAsync(
        GsvInstallation install,
        string modelPath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(modelPath))
        {
            return null;
        }

        Directory.CreateDirectory(install.TempDir);
        var scriptPath = Path.Combine(install.TempDir, ScriptFileName);
        await File.WriteAllTextAsync(scriptPath, Script, new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);

        var environment = GsvEnvironment.BuildBaseEnvironment(install, GsvVersions.Get(GsvVersions.DefaultId));
        string? payload = null;

        await ProcessRunner.RunAsync(
            install.PythonExe,
            ["-s", scriptPath, modelPath],
            install.Root,
            environment,
            line =>
            {
                var index = line.IndexOf(Marker, StringComparison.Ordinal);
                if (index >= 0)
                {
                    payload = line[(index + Marker.Length)..];
                }
            },
            cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("version", out var version)
                ? version.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>从压缩包内的相对路径推测版本。</summary>
    /// <param name="relativePath">压缩包内的相对路径或文件名。</param>
    /// <param name="fallback">找不到线索时的返回值。</param>
    /// <returns>版本标识。</returns>
    /// <remarks>
    /// 权重目录的命名（<c>SoVITS_weights_v2ProPlus</c>）和官方预训练目录的命名
    /// （<c>gsv-v2final-pretrained</c>）都带版本字样，按路径匹配比读文件内容快得多。
    /// </remarks>
    public static string GuessVersionFromPath(string relativePath, string fallback)
    {
        var text = relativePath.Replace('\\', '/').ToLowerInvariant();

        // 长的在前，否则 v2ProPlus 会先被 v2Pro 命中。
        foreach (var version in GsvVersions.All.OrderByDescending(version => version.Id.Length))
        {
            if (text.Contains(version.Id.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return version.Id;
            }
        }

        return fallback;
    }

    /// <summary>在整合包 Python 中运行的探测脚本。</summary>
    private const string Script = """
        import json
        import sys
        import traceback

        MARKER = "@@GSVVER@@"

        result = {}
        try:
            import torch

            data = torch.load(sys.argv[1], map_location="cpu", weights_only=False)
            config = data.get("config") or {}
            model = config.get("model") or {}
            train = config.get("train") or {}

            version = model.get("version")
            if not version:
                saved = str(train.get("half_weights_save_dir") or "")
                for candidate in ("v2ProPlus", "v2Pro", "v4", "v3", "v2", "v1"):
                    if saved.endswith(candidate):
                        version = candidate
                        break

            result["version"] = version
            result["info"] = data.get("info")
        except Exception:
            result["error"] = traceback.format_exc()

        sys.stdout.write(MARKER + json.dumps(result, ensure_ascii=False) + "\n")
        sys.stdout.flush()
        """;
}
