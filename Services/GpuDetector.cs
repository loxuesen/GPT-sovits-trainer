using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>检测本机可用于训练的独立显卡。</summary>
/// <remarks>
/// 首选方式是让 GPT-SoVITS 自带的 <c>config.py</c> 自己判断：它会用 PyTorch 枚举设备，
/// 并排除显存不足 4GB、算力低于 5.3 的设备。这样得到的编号与训练脚本实际使用的
/// <c>CUDA_VISIBLE_DEVICES</c> 完全一致。核显没有 CUDA 能力，不会出现在结果里。
/// PyTorch 探测失败时退回到 nvidia-smi，它同样只列出 NVIDIA 独立显卡。
/// </remarks>
public static class GpuDetector
{
    private const string ProbeMarker = "@@GSVPROBE@@";
    private const string ProbeFileName = "gsvtrainer_probe.py";

    /// <summary>探测可用显卡。</summary>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="cancellationToken">用于中断探测。</param>
    /// <returns>探测结果；两种方式都失败时返回不含设备的结果。</returns>
    public static async Task<GpuProbeResult> ProbeAsync(GsvInstallation install, CancellationToken cancellationToken)
    {
        var torchResult = await ProbeWithTorchAsync(install, cancellationToken).ConfigureAwait(false);
        if (torchResult is not null)
        {
            return torchResult;
        }

        var nvidiaResult = await ProbeWithNvidiaSmiAsync(cancellationToken).ConfigureAwait(false);
        return nvidiaResult ?? GpuProbeResult.Unavailable("未能检测到 NVIDIA 独立显卡，训练将退回 CPU，速度极慢。");
    }

    private static async Task<GpuProbeResult?> ProbeWithTorchAsync(
        GsvInstallation install,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(install.TempDir);
            var scriptPath = Path.Combine(install.TempDir, ProbeFileName);
            await File.WriteAllTextAsync(scriptPath, ProbeScript, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);

            var environment = GsvEnvironment.BuildBaseEnvironment(install, GsvVersions.Get(GsvVersions.DefaultId));
            var payload = new StringBuilder();
            string? marker = null;

            var exitCode = await ProcessRunner.RunAsync(
                install.PythonExe,
                ["-s", scriptPath],
                install.Root,
                environment,
                line =>
                {
                    var index = line.IndexOf(ProbeMarker, StringComparison.Ordinal);
                    if (index >= 0)
                    {
                        marker = line[(index + ProbeMarker.Length)..];
                    }
                },
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0 || string.IsNullOrWhiteSpace(marker))
            {
                return null;
            }

            using var document = JsonDocument.Parse(marker);
            var root = document.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
            {
                return null;
            }

            var indices = ReadIntArray(root, "gpu_index");
            var names = ReadStringArray(root, "gpu_names");
            var vram = ReadDoubleArray(root, "gpu_vram");
            var isGpu = root.TryGetProperty("is_gpu", out var gpuFlag) && gpuFlag.ValueKind == JsonValueKind.True;
            var isHalf = root.TryGetProperty("is_half", out var halfFlag) && halfFlag.ValueKind == JsonValueKind.True;
            var gpuCount = root.TryGetProperty("gpu_count", out var countElement) ? countElement.GetInt32() : 0;

            var devices = isGpu
                ? indices.Select((index, position) => new GpuDevice
                {
                    Index = index,
                    Name = position < names.Count ? names[position] : $"GPU {index}",
                    VramGb = position < vram.Count ? vram[position] : 0,
                }).ToList()
                : [];

            return new GpuProbeResult
            {
                FromTorch = true,
                IsGpuAvailable = devices.Count > 0,
                IsHalf = isHalf,
                GpuCount = gpuCount,
                Devices = devices,
                Error = devices.Count > 0
                    ? null
                    : gpuCount > 0
                        ? $"检测到 {gpuCount} 个设备，但都不满足 GPT-SoVITS 的最低要求（显存 4GB 以上、算力 5.3 以上）。"
                        : "未检测到支持 CUDA 的独立显卡。",
            };
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException
                                              or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static async Task<GpuProbeResult?> ProbeWithNvidiaSmiAsync(CancellationToken cancellationToken)
    {
        try
        {
            var lines = new List<string>();
            var exitCode = await ProcessRunner.RunAsync(
                "nvidia-smi",
                ["--query-gpu=index,name,memory.total", "--format=csv,noheader,nounits"],
                Environment.SystemDirectory,
                null,
                line => lines.Add(line),
                cancellationToken).ConfigureAwait(false);

            if (exitCode != 0)
            {
                return null;
            }

            var devices = new List<GpuDevice>();
            foreach (var line in lines)
            {
                var parts = line.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length < 3 || !int.TryParse(parts[0], out var index))
                {
                    continue;
                }

                _ = double.TryParse(parts[2], out var megabytes);
                devices.Add(new GpuDevice
                {
                    Index = index,
                    Name = parts[1],
                    VramGb = Math.Round(megabytes / 1024.0, 1),
                });
            }

            if (devices.Count == 0)
            {
                return null;
            }

            return new GpuProbeResult
            {
                FromTorch = false,
                IsGpuAvailable = true,
                IsHalf = true,
                GpuCount = devices.Count,
                Devices = devices,
            };
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static List<int> ReadIntArray(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number).Select(v => v.GetInt32()).ToList()
            : [];

    private static List<string> ReadStringArray(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray().Select(v => v.GetString() ?? string.Empty).ToList()
            : [];

    private static List<double> ReadDoubleArray(JsonElement root, string name) =>
        root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray()
                .Where(v => v.ValueKind == JsonValueKind.Number)
                .Select(v => v.GetDouble())
                .ToList()
            : [];

    /// <summary>在整合包 Python 中运行的探测脚本，输出一行以标记开头的 JSON。</summary>
    private const string ProbeScript = """
        import json
        import os
        import sys
        import traceback

        MARKER = "@@GSVPROBE@@"

        def emit(payload):
            sys.stdout.write(MARKER + json.dumps(payload, ensure_ascii=False) + "\n")
            sys.stdout.flush()

        try:
            sys.path.insert(0, os.getcwd())
            os.environ.setdefault("language", "zh_CN")
            import torch
            import config

            indices = sorted(int(i) for i in config.GPU_INDEX)
            names = {}
            for info in config.GPU_INFOS:
                parts = info.split("\t", 1)
                if len(parts) == 2:
                    try:
                        names[int(parts[0])] = parts[1]
                    except ValueError:
                        pass

            vram = []
            for index in indices:
                try:
                    vram.append(round(torch.cuda.get_device_properties(index).total_memory / (1024 ** 3), 2))
                except Exception:
                    vram.append(0.0)

            emit({
                "ok": True,
                "gpu_index": indices,
                "gpu_names": [names.get(i, "GPU %d" % i) for i in indices],
                "gpu_vram": vram,
                "is_gpu": bool(config.IS_GPU),
                "is_half": bool(config.is_half),
                "gpu_count": int(config.GPU_COUNT),
            })
        except Exception:
            emit({"ok": False, "error": traceback.format_exc()})
        """;
}
