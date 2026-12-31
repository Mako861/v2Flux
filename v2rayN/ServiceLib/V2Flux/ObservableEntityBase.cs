#nullable enable
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ServiceLib.V2Flux;

/// <summary>
/// Lightweight INotifyPropertyChanged base class for persisted entity/config models
/// bound directly in ReactiveUI views. Declares zero public properties so SQLite
/// table mappings and JSON serialization schemas remain 100% unchanged.
/// </summary>
public abstract class ObservableEntityBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
