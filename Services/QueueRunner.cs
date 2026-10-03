using System.IO;
using System.Text;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>按顺序执行任务队列，一个任务跑完四个阶段后自动开始下一个。</summary>
public sealed class QueueRunner
{
    private CancellationTokenSource? _cancellation;
    private Task? _loop;

    /// <summary>每收到一行子进程输出时触发，同时已写入该任务的日志文件。</summary>
    public event Action<string>? Output;

    /// <summary>队列整体状态发生变化时触发。</summary>
    public event Action? StateChanged;

    /// <summary>队列跑完或被停止后触发。</summary>
    public event Action? Finished;

    /// <summary>当前是否正在执行队列。</summary>
    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>开始执行队列。</summary>
    /// <param name="queue">任务列表，按界面顺序执行。</param>
    /// <param name="install">已校验的安装目录。</param>
    /// <param name="gpu">启动时探测到的显卡信息。</param>
    /// <remarks>已成功的任务会被跳过，方便在一次中断后继续。</remarks>
    public void Start(IReadOnlyList<TrainingTask> queue, GsvInstallation install, GpuProbeResult gpu)
    {
        if (IsRunning)
        {
            return;
        }

        _cancellation = new CancellationTokenSource();
        var snapshot = queue.ToList();
        var token = _cancellation.Token;
        _loop = Task.Run(() => RunAsync(snapshot, install, gpu, token), CancellationToken.None);
    }

    /// <summary>请求停止；当前子进程会被连同进程树一起结束。</summary>
    public void Stop() => _cancellation?.Cancel();

    private async Task RunAsync(
        List<TrainingTask> queue,
        GsvInstallation install,
        GpuProbeResult gpu,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.LogDirectory);

            foreach (var task in queue)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (task.State == TaskState.Success)
                {
                    Output?.Invoke($"跳过已完成的角色：{task.CharacterName}");
                    continue;
                }

                var stopQueue = await RunSingleAsync(task, install, gpu, cancellationToken).ConfigureAwait(false);
                if (stopQueue)
                {
                    break;
                }
            }
        }
        finally
        {
            StateChanged?.Invoke();
            Finished?.Invoke();
        }
    }

    /// <summary>执行单个任务。</summary>
    /// <returns>队列是否应当停止。</returns>
    private async Task<bool> RunSingleAsync(
        TrainingTask task,
        GsvInstallation install,
        GpuProbeResult gpu,
        CancellationToken cancellationToken)
    {
        var logPath = Path.Combine(
            SettingsStore.LogDirectory,
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{Sanitize(task.CharacterName)}.log");
        task.LogFile = logPath;

        task.State = TaskState.Running;
        task.StartedAt = DateTime.Now;
        task.FinishedAt = null;
        task.ErrorMessage = null;
        task.Progress = 0;
        task.Stage = "准备中";
        task.Detail = string.Empty;
        StateChanged?.Invoke();

        Output?.Invoke(string.Empty);
        Output?.Invoke($"========== 开始训练：{task.CharacterName} ==========");

        StreamWriter? writer = null;
        try
        {
            writer = new StreamWriter(logPath, append: false, Encoding.UTF8) { AutoFlush = true };
            var logWriter = writer;

            GsvPipeline.Validate(task, install);

            var context = new PipelineContext
            {
                Install = install,
                Task = task,
                Gpu = gpu,
                Log = line =>
                {
                    logWriter.WriteLine(line);
                    Output?.Invoke(line);
                },
                Report = (stage, detail, progress) =>
                {
                    task.Stage = stage;
                    task.Detail = detail;
                    task.Progress = progress;
                },
            };

            await GsvPipeline.RunAsync(context, cancellationToken).ConfigureAwait(false);

            task.State = TaskState.Success;
            task.Stage = "已完成";
            task.Detail = string.Empty;
            task.Progress = 1;
            Output?.Invoke($"========== 完成：{task.CharacterName} ==========");
            return false;
        }
        catch (OperationCanceledException)
        {
            task.State = TaskState.Cancelled;
            task.Stage = "已停止";
            task.ErrorMessage = "被用户停止。";
            Output?.Invoke($"========== 已停止：{task.CharacterName} ==========");
            return true;
        }
        catch (Exception exception)
        {
            task.State = TaskState.Failed;
            task.Stage = "失败";
            task.ErrorMessage = exception.Message;
            Output?.Invoke($"!!!!!!!!!! {task.CharacterName} 失败：{exception.Message}");
            return task.Settings.StopQueueOnFailure;
        }
        finally
        {
            task.FinishedAt = DateTime.Now;
            StateChanged?.Invoke();

            if (writer is not null)
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "task" : cleaned;
    }
}
