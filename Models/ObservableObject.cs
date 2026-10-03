using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GsvTrainer.Models;

/// <summary>提供 <see cref="INotifyPropertyChanged"/> 的最小实现。</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>写入字段并在值变化时发出通知。</summary>
    /// <typeparam name="T">字段类型。</typeparam>
    /// <param name="field">字段引用。</param>
    /// <param name="value">新值。</param>
    /// <param name="name">属性名，由编译器填充。</param>
    /// <returns>值确实发生变化时为 <see langword="true"/>。</returns>
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    /// <summary>发出属性变更通知。</summary>
    /// <param name="name">属性名。</param>
    protected void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
