using System.Globalization;
using System.Text;

namespace GsvTrainer.Services;

/// <summary>对 GPT-SoVITS 训练配置做定点改写的极简 YAML 工具。</summary>
/// <remarks>
/// 只处理 <c>s1longer*.yaml</c> 这种「一级小节 + 两级键值」的固定结构。按行改写可以完整保留
/// 原文件的注释与键顺序，避免为一个配置文件引入完整的 YAML 依赖。覆盖键写作
/// <c>小节.键</c>；不含点号的键按顶层键处理，缺失时追加到文件末尾。
/// </remarks>
public static class YamlLite
{
    /// <summary>把一个字符串写成单引号 YAML 标量。</summary>
    /// <param name="value">原始字符串。</param>
    /// <returns>可直接写入 YAML 的标量文本。</returns>
    /// <remarks>用单引号是因为 Windows 路径里的反斜杠在双引号 YAML 中会被当成转义符。</remarks>
    public static string Scalar(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>把一个整数写成 YAML 标量。</summary>
    /// <param name="value">整数值。</param>
    /// <returns>标量文本。</returns>
    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>把一个布尔值写成 YAML 标量。</summary>
    /// <param name="value">布尔值。</param>
    /// <returns><c>true</c> 或 <c>false</c>。</returns>
    public static string Bool(bool value) => value ? "true" : "false";

    /// <summary>按 <c>小节.键</c> 改写 YAML 文本中的取值。</summary>
    /// <param name="yamlText">原始 YAML 文本。</param>
    /// <param name="overrides">键为 <c>小节.键</c> 或顶层键名，值为完整 YAML 标量文本。</param>
    /// <returns>改写后的 YAML 文本。</returns>
    public static string ApplyOverrides(string yamlText, IReadOnlyDictionary<string, string> overrides)
    {
        var remaining = new Dictionary<string, string>(overrides, StringComparer.Ordinal);
        var lines = yamlText.Replace("\r\n", "\n").Split('\n').ToList();
        var sectionHeaders = new Dictionary<string, int>(StringComparer.Ordinal);
        var currentSection = string.Empty;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var trimmedEnd = line.TrimEnd();
            if (line.Length == 0 || trimmedEnd.StartsWith('#'))
            {
                continue;
            }

            if (!char.IsWhiteSpace(line[0]))
            {
                var colon = trimmedEnd.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }

                var name = trimmedEnd[..colon].Trim();
                if (trimmedEnd[(colon + 1)..].Trim().Length == 0)
                {
                    currentSection = name;
                    sectionHeaders.TryAdd(name, i);
                }
                else
                {
                    currentSection = string.Empty;
                    if (remaining.Remove(name, out var topLevelValue))
                    {
                        lines[i] = $"{name}: {topLevelValue}";
                    }
                }

                continue;
            }

            if (currentSection.Length == 0)
            {
                continue;
            }

            var separator = line.IndexOf(':');
            if (separator < 0)
            {
                continue;
            }

            var keyName = line[..separator].Trim();
            if (remaining.Remove($"{currentSection}.{keyName}", out var value))
            {
                var indent = line[..(line.Length - line.TrimStart().Length)];
                lines[i] = $"{indent}{keyName}: {value}";
            }
        }

        var insertions = new List<(int Index, List<string> Body)>();
        foreach (var group in remaining.GroupBy(pair => DescribeSection(pair.Key)))
        {
            var indent = group.Key.Length == 0 ? string.Empty : "  ";
            var body = group
                .Select(pair => $"{indent}{DescribeKey(group.Key, pair.Key)}: {pair.Value}")
                .ToList();

            var at = sectionHeaders.TryGetValue(group.Key, out var header) ? header + 1 : TrailingContentIndex(lines);
            insertions.Add((at, body));
        }

        foreach (var (index, body) in insertions.OrderByDescending(insertion => insertion.Index))
        {
            lines.InsertRange(Math.Clamp(index, 0, lines.Count), body);
        }

        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    private static string DescribeSection(string key)
    {
        var separator = key.IndexOf('.', StringComparison.Ordinal);
        return separator < 0 ? string.Empty : key[..separator];
    }

    private static string DescribeKey(string section, string key) =>
        section.Length == 0 ? key : key[(section.Length + 1)..];

    private static int TrailingContentIndex(List<string> lines) =>
        lines.Count > 0 && lines[^1].Length == 0 ? lines.Count - 1 : lines.Count;
}
