using System.ComponentModel;

namespace PowerX.App.Views;

/// <summary>"Label / value" row, with an optional second value, that updates in place (no
/// ItemsSource churn).</summary>
public sealed class NameValueVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private string _name = "";
    private string _value = "";
    private string _value2 = "";

    public string Name
    {
        get => _name;
        set { if (_name == value) return; _name = value; Raise(nameof(Name)); }
    }

    public string Value
    {
        get => _value;
        set { if (_value == value) return; _value = value; Raise(nameof(Value)); }
    }

    public string Value2
    {
        get => _value2;
        set { if (_value2 == value) return; _value2 = value; Raise(nameof(Value2)); }
    }

    private void Raise(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
