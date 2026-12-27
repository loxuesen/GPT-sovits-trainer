using System.IO;
using System.Text;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>不打开界面就能验证环境、显卡与训练配置生成是否正确的自检入口。</summary>
/// <remarks>用 <c>GSVTrainer.exe --selftest [报告路径]</c> 运行。</remarks>
public static class SelfTest
{
    /// <summary>执行全部自检并把报告写到磁盘。</summary>
    /// <param name="reportPath">报告输出路径。</param>
    /// <returns>报告的完整文本。</returns>
    public static async Task<string> RunAsync(string reportPath)
    {
        var report = new StringBuilder();
        void Line(string text = "") => report.Append(text).Append('\n');

        Line("=== GPT-SoVITS 训练流水线 · 自检 ===");
        Line($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        Line();

        var install = GsvLocator.Locate();
        if (install is null)
        {
            Line("[安装检测] 失败：设置里没有记录有效的 GPT-SoVITS 目录。");
            Line("           请先启动一次图形界面并选定安装目录。");
            return await FlushAsync(report, reportPath).ConfigureAwait(false);
        }

        Line($"[安装检测] 通过：{install.Root}");
        Line($"[安装检测] Python：{install.PythonExe}（存在 {File.Exists(install.PythonExe)}）");

        GsvEnvironment.EnsureLayout(install);
        var pthPath = Path.Combine(install.SitePackages, "users.pth");
        Line($"[模块路径] {pthPath}");
        if (File.Exists(pthPath))
        {
            foreach (var entry in File.ReadAllLines(pthPath))
            {
                Line($"           {entry}");
            }
        }
        else
        {
            Line("           缺失！子进程将找不到 tools 与 GPT_SoVITS。");
        }

        Line();
        Line("[显卡检测] 正在调用 GPT-SoVITS 自带的 config.py…");
        var gpu = await GpuDetector.ProbeAsync(install, CancellationToken.None).ConfigureAwait(false);
        Line($"[显卡检测] 来源：{(gpu.FromTorch ? "PyTorch / config.py" : "nvidia-smi 回退或失败")}");
        Line($"[显卡检测] 可用显卡数：{gpu.Devices.Count}，半精度：{(gpu.IsHalf ? "开" : "关")}");
        foreach (var device in gpu.Devices)
        {
            Line($"           {device.Display}");
        }

        if (gpu.Devices.Count == 0)
        {
            Line($"[显卡检测] 提示：{gpu.Error}");
        }

        Line($"[显卡检测] 自动选中的 GPU 卡号：{gpu.GpuNumbers}");

        Line();
        Line("[配置生成] 为每个版本渲染一遍训练配置，检查键是否齐备。");
        var scratch = Path.Combine(install.TempDir, "gsvtrainer-selftest");
        Directory.CreateDirectory(scratch);

        foreach (var version in GsvVersions.All)
        {
            var task = new TrainingTask
            {
                CharacterName = "自检样例",
                AudioDir = install.Root,
                Settings = new PipelineSettings
                {
                    Version = version.Id,
                    GpuNumbers = gpu.GpuNumbers.Length > 0 ? gpu.GpuNumbers : "0",
                },
            };

            try
            {
                var s2 = GsvPipeline.BuildSovitsConfig(install, task, gpu, version, out var s2Batch);
                var s2Path = Path.Combine(scratch, $"s2-{version.Id}.json");
                File.WriteAllText(s2Path, s2);

                var s1 = GsvPipeline.BuildGptConfig(install, task, gpu, version, out var s1Batch);
                var s1Path = Path.Combine(scratch, $"s1-{version.Id}.yaml");
                File.WriteAllText(s1Path, s1, new UTF8Encoding(false));

                Line($"  {version.Id,-11} SoVITS batch={s2Batch} → {Path.GetFileName(s2Path)}    "
                     + $"GPT batch={s1Batch} → {Path.GetFileName(s1Path)}");
            }
            catch (Exception exception)
            {
                Line($"  {version.Id,-11} 失败：{exception.Message}");
            }
        }

        Line();
        Line($"[配置生成] 产物目录：{scratch}");
        Line();
        Line("[GPT 权重保存] 默认目录与原版 WebUI 的 GPT_weight_version2root 一致");
        foreach (var version in GsvVersions.All)
        {
            var directory = GsvPipeline.ResolveGptWeightDirectory(install, version);
            var expected = Path.Combine(install.Root, version.GptWeightRoot);
            var same = string.Equals(Path.GetFullPath(directory), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
            Line($"  {version.Id,-11} {directory} → {(same ? "一致" : "不一致")}");
        }

        Line($"  保存频率 5 / 总轮数 4 → 实际保存频率 {GsvPipeline.EffectiveSaveEvery(5, 4)}，最后保存轮次 {GsvPipeline.LastGptSaveEpoch(5, 4)}");
        Line($"  保存频率 20 / 总轮数 50 → 实际保存频率 {GsvPipeline.EffectiveSaveEvery(20, 50)}，最后保存轮次 {GsvPipeline.LastGptSaveEpoch(20, 50)}");

        Line();
        Line("[任务校验] 用一个不存在的语音目录触发校验，确认错误信息可读。");
        try
        {
            GsvPipeline.Validate(
                new TrainingTask { CharacterName = "自检样例", AudioDir = Path.Combine(install.Root, "不存在的目录") },
                install);
            Line("           未按预期报错。");
        }
        catch (PipelineStageException exception)
        {
            Line($"           按预期报错：{exception.Message}");
        }
        catch (Exception exception)
        {
            Line($"           报错但不是 PipelineStageException：{exception.GetType().Name} {exception.Message}");
        }

        Line();
        Line("[编码] 子进程输出里 UTF-8 与 GBK 混流时能否正确解码");
        var captured = new List<string>();
        try
        {
            var probePath = Path.Combine(install.TempDir, "gsvtrainer_encoding_probe.py");
            await File.WriteAllTextAsync(probePath, EncodingProbeScript, new UTF8Encoding(false)).ConfigureAwait(false);

            var environment = GsvEnvironment.BuildBaseEnvironment(install, GsvVersions.Get(GsvVersions.DefaultId));
            await ProcessRunner.RunAsync(
                install.PythonExe,
                ["-s", probePath],
                install.Root,
                environment,
                captured.Add,
                CancellationToken.None).ConfigureAwait(false);

            foreach (var line in captured)
            {
                Line($"        {line}");
            }

            var utf8Ok = captured.Any(line =>
                line.StartsWith("UTF8-OK", StringComparison.Ordinal) && line.Contains("千绘莉测试模型"));
            var gbkOk = captured.Any(line =>
                line.StartsWith("GBK-OK", StringComparison.Ordinal) && line.Contains("千绘莉测试模型"));

            Line($"        UTF-8 行：{(utf8Ok ? "正确" : "失败")}    GBK 行：{(gbkOk ? "正确" : "失败")}");
            Line(utf8Ok && gbkOk ? "        两种编码都还原正确 → 通过" : "        解码结果异常 → 失败");
        }
        catch (Exception exception)
        {
            Line($"        失败：{exception.Message}");
        }

        Line();
        Line("[保存频率] 收进总轮数，避免一个模型都存不下");
        foreach (var (requested, total) in new[] { (5, 4), (4, 4), (5, 50) })
        {
            Line($"        设置 {requested} / 总轮数 {total} → 实际 {GsvPipeline.EffectiveSaveEvery(requested, total)}");
        }

        Line();
        Line("=== 自检结束 ===");
        return await FlushAsync(report, reportPath).ConfigureAwait(false);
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

    /// <summary>同时写出 UTF-8 与 GBK 两种中文，用来验证解码回退。</summary>
    private const string EncodingProbeScript = """
        import sys

        # Python 层按 PYTHONIOENCODING 输出 UTF-8
        print("UTF8-OK 中文测试 千绘莉测试模型")

        # 模拟 PyTorch 等原生库：绕过文本编码，直接按 ANSI 代码页往字节流写
        sys.stdout.flush()
        sys.stdout.buffer.write("GBK-OK 中文测试 千绘莉测试模型\n".encode("gbk"))
        sys.stdout.buffer.flush()
        """;
}
