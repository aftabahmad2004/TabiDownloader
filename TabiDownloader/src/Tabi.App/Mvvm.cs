using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace Tabi.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>An empty name tells WPF that every property changed.</summary>
    public void RaiseAll() => Raise(string.Empty);
}

public sealed class Command(Func<object?, Task> execute) : ICommand
{
    public Command(Action<object?> execute) : this(p => { execute(p); return Task.CompletedTask; }) { }

    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;

    public async void Execute(object? parameter)
    {
        try { await execute(parameter); }
        catch (Exception e) { MessageBox.Show(e.Message, "Tabi Downloader", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
