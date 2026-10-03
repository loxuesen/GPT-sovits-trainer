using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GsvTrainer.Controls;

/// <summary>滑块加数值输入框，对应 GPT-SoVITS WebUI 里 <c>gr.Slider</c> 的交互。</summary>
/// <remarks>
/// 取值范围由调用方通过 <see cref="Minimum"/> / <see cref="Maximum"/> / <see cref="Step"/> 传入，
/// 与 <c>webui.py</c> 中同名滑块的参数保持一致。
/// <para>
/// 数据流是单向的：模型的取值写进滑块，只有用户拖动或手工输入才会写回模型。
/// 不能用双向绑定代替——绑定激活期间 <see cref="Minimum"/> 与 <see cref="Maximum"/> 是先后解析的，
/// 中间态会让滑块把钳制后的值回写进模型，静默改坏用户参数。
/// </para>
/// </remarks>
public partial class SliderField : UserControl
{
    /// <summary>滑块上方的说明文字。</summary>
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(SliderField), new PropertyMetadata(string.Empty));

    /// <summary>当前取值，双向绑定到参数属性。</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(SliderField),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnValueChanged));

    /// <summary>下限。</summary>
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(SliderField), new PropertyMetadata(0.0, OnRangeChanged));

    /// <summary>上限。</summary>
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(SliderField), new PropertyMetadata(1.0, OnRangeChanged));

    /// <summary>步长，同时作为滑块的刻度间隔。</summary>
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(SliderField), new PropertyMetadata(1.0, OnRangeChanged));

    /// <summary>是否按整数显示与取值。</summary>
    public static readonly DependencyProperty IsIntegerProperty = DependencyProperty.Register(
        nameof(IsInteger), typeof(bool), typeof(SliderField), new PropertyMetadata(true, OnValueChanged));

    private bool _syncing;

    /// <summary>创建一个滑块字段。</summary>
    public SliderField()
    {
        InitializeComponent();
        Track.ValueChanged += OnTrackValueChanged;
        ValueBox.LostFocus += (_, _) => CommitText();
        ValueBox.KeyDown += OnValueBoxKeyDown;
        UpdateText();
    }

    /// <summary>说明文字。</summary>
    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>当前取值。</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>下限。</summary>
    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    /// <summary>上限。</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>步长。</summary>
    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    /// <summary>是否按整数显示与取值。</summary>
    public bool IsInteger
    {
        get => (bool)GetValue(IsIntegerProperty);
        set => SetValue(IsIntegerProperty, value);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var field = (SliderField)d;
        field.SyncTrackFromValue();
        field.UpdateText();
    }

    private static void OnRangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((SliderField)d).SyncTrackFromValue();

    /// <summary>把模型取值单向写进滑块。</summary>
    private void SyncTrackFromValue()
    {
        if (Track is null)
        {
            return;
        }

        var minimum = Minimum;
        var maximum = Math.Max(Maximum, minimum);
        var step = Step > 0 ? Step : 1;

        _syncing = true;
        try
        {
            Track.Minimum = minimum;
            Track.Maximum = maximum;
            Track.TickFrequency = step;
            Track.SmallChange = step;
            Track.LargeChange = step;
            Track.Value = Math.Clamp(Value, minimum, maximum);
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>滑块被用户拖动时写回模型；程序同步期间的变化一律忽略。</summary>
    private void OnTrackValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        Value = e.NewValue;
    }

    private void OnValueBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        CommitText();
        e.Handled = true;
    }

    private void CommitText()
    {
        var text = ValueBox.Text?.Trim() ?? string.Empty;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed)
            || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
        {
            var minimum = Minimum;
            var maximum = Math.Max(Maximum, minimum);
            Value = Math.Clamp(IsInteger ? Math.Round(parsed) : parsed, minimum, maximum);
        }

        UpdateText();
    }

    private void UpdateText()
    {
        if (ValueBox is null)
        {
            return;
        }

        ValueBox.Text = IsInteger
            ? ((int)Math.Round(Value)).ToString(CultureInfo.InvariantCulture)
            : Value.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
