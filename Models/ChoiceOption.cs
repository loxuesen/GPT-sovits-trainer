namespace GsvTrainer.Models;

/// <summary>下拉框的一项：<see cref="Value"/> 是传给 GPT-SoVITS 脚本的原始取值，<see cref="Display"/> 是给人看的中文说明。</summary>
/// <param name="Value">脚本参数取值，例如 <c>large-v3-turbo</c>、<c>zh</c>、<c>float32</c>。</param>
/// <param name="Display">界面上显示的文本。</param>
public sealed record ChoiceOption(string Value, string Display)
{
    /// <inheritdoc />
    public override string ToString() => Display;
}
