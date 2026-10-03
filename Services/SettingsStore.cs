using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using GsvTrainer.Models;

namespace GsvTrainer.Services;

/// <summary>把 <see cref="AppState"/> 以 JSON 形式存放到漫游配置目录。</summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>配置目录 <c>%APPDATA%\GSVTrainer</c>。</summary>
    public static string StateDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GSVTrainer");

    /// <summary>配置文件路径。</summary>
    public static string StateFile => Path.Combine(StateDirectory, "state.json");

    /// <summary>任务日志目录。</summary>
    public static string LogDirectory => Path.Combine(StateDirectory, "logs");

    /// <summary>读取状态；文件缺失或损坏时返回默认状态。</summary>
    /// <returns>应用状态。</returns>
    public static AppState Load()
    {
        try
        {
            if (!File.Exists(StateFile))
            {
                return new AppState();
            }

            var json = File.ReadAllText(StateFile);
            var state = JsonSerializer.Deserialize<AppState>(json, Options) ?? new AppState();

            // 上次退出时正在运行的任务不可能还在跑，恢复为等待状态。
            foreach (var task in state.Queue.Where(t => t.State == TaskState.Running))
            {
                task.State = TaskState.Pending;
                task.Stage = "等待中";
                task.Progress = 0;
                task.StartedAt = null;
            }

            return state;
        }
        catch (JsonException)
        {
            return new AppState();
        }
        catch (IOException)
        {
            return new AppState();
        }
    }

    /// <summary>保存状态。</summary>
    /// <param name="state">要写入的应用状态。</param>
    public static void Save(AppState state)
    {
        try
        {
            Directory.CreateDirectory(StateDirectory);
            File.WriteAllText(StateFile, JsonSerializer.Serialize(state, Options));
        }
        catch (IOException)
        {
            // 磁盘写失败不应打断正在进行的训练。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
