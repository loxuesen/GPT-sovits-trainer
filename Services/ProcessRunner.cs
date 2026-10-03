using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace GsvTrainer.Services;

/// <summary>启动一个子进程并实时转发它的标准输出与标准错误。</summary>
public static class ProcessRunner
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static Encoding? ansiEncoding;

    /// <summary>运行一个进程，直到它退出或被取消。</summary>
    /// <param name="fileName">可执行文件路径。</param>
    /// <param name="arguments">参数列表，逐个传参以免手工处理引号。</param>
    /// <param name="workingDirectory">子进程的工作目录。</param>
    /// <param name="environment">额外写入的环境变量。</param>
    /// <param name="onLine">每收到一行输出时回调，标准输出与标准错误都会进来。</param>
    /// <param name="cancellationToken">取消时连同子进程树一并结束。</param>
    /// <param name="onStarted">进程启动后回调，便于上层记录 PID。</param>
    /// <returns>子进程的退出码；因取消而结束时为 -1。</returns>
    /// <remarks>
    /// 直接读字节流而不是用 <see cref="Process.BeginOutputReadLine"/>，因为同一个子进程会混用两种编码：
    /// Python 层的输出按 <c>PYTHONIOENCODING=utf-8</c> 走 UTF-8，而 PyTorch、c10d 这类原生库直接经
    /// C 运行时的 ANSI 代码页写出，中文落在 GBK 上。统一按 UTF-8 解码会让后者变成一片替换字符。
    /// </remarks>
    public static async Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        Action<string>? onLine,
        CancellationToken cancellationToken,
        Action<int>? onStarted = null)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

        if (!process.Start())
        {
            throw new InvalidOperationException($"无法启动进程：{fileName}");
        }

        onStarted?.Invoke(process.Id);

        // 先起两个读取任务把管道抽干，否则子进程可能因为管道写满而卡住。
        var pumpOutput = PumpAsync(process.StandardOutput.BaseStream, onLine).ConfigureAwait(false);
        var pumpError = PumpAsync(process.StandardError.BaseStream, onLine).ConfigureAwait(false);

        await using var registration = cancellationToken.Register(() => TryKillTree(process));

        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await pumpOutput;
            await pumpError;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }

        return cancellationToken.IsCancellationRequested ? -1 : process.ExitCode;
    }

    /// <summary>按行抽取字节流并逐行解码。</summary>
    /// <param name="stream">子进程的输出流。</param>
    /// <param name="onLine">每行回调。</param>
    /// <returns>流读到结尾时完成的任务。</returns>
    private static async Task PumpAsync(Stream stream, Action<string>? onLine)
    {
        var buffer = new byte[8192];
        var pending = new List<byte>(512);
        var skipNextLineFeed = false;

        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer).ConfigureAwait(false);
            }
            catch (IOException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (read <= 0)
            {
                break;
            }

            for (var index = 0; index < read; index++)
            {
                var value = buffer[index];
                switch (value)
                {
                    // tqdm 的进度条用裸 \r 覆写同一行，两种换行都要当行尾。
                    case (byte)'\r':
                        Emit(pending, onLine);
                        skipNextLineFeed = true;
                        break;

                    case (byte)'\n':
                        if (!skipNextLineFeed)
                        {
                            Emit(pending, onLine);
                        }

                        skipNextLineFeed = false;
                        break;

                    default:
                        skipNextLineFeed = false;
                        pending.Add(value);
                        break;
                }
            }
        }

        if (pending.Count > 0)
        {
            Emit(pending, onLine);
        }
    }

    private static void Emit(List<byte> pending, Action<string>? onLine)
    {
        if (onLine is null)
        {
            pending.Clear();
            return;
        }

        var bytes = pending.ToArray();
        pending.Clear();
        onLine(Decode(bytes));
    }

    /// <summary>先按严格 UTF-8 解码，失败则按系统 ANSI 代码页解。</summary>
    /// <param name="bytes">一行原始字节。</param>
    /// <returns>解码后的文本。</returns>
    private static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return ResolveAnsiEncoding().GetString(bytes);
        }
    }

    private static Encoding ResolveAnsiEncoding()
    {
        if (ansiEncoding is not null)
        {
            return ansiEncoding;
        }

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            ansiEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            // 取不到代码页时退化为 Latin-1：至少逐字节一一对应，不会产生替换字符。
            ansiEncoding = Encoding.Latin1;
        }

        return ansiEncoding;
    }

    private static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 进程在注册与结束之间自行退出，无需再杀。
        }
        catch (NotSupportedException)
        {
            // 极少数平台上不支持整树结束，退化为结束单个进程。
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
