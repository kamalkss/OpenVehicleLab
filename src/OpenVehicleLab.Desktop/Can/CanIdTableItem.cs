using System.ComponentModel;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>A row on screen that keeps its place, its selection and the keyboard focus while its numbers change.</summary>
internal sealed class CanIdTableItem(CanIdRow row) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public CanIdRow Row { get; private set; } = row;

    public void Update(CanIdRow row)
    {
        Row = row;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Row)));
    }
}
