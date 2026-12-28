using System.Collections.ObjectModel;
using System.Windows.Controls;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>Table with one row per CAN identifier, for a recording and for frames that arrive now.</summary>
public partial class CanIdTableView : UserControl
{
    private readonly ObservableCollection<CanIdTableItem> _items = [];

    public CanIdTableView()
    {
        InitializeComponent();
        IdGrid.ItemsSource = _items;
    }

    public event Action<CanIdKey>? Selected;

    /// <summary>Shows these rows. Rows that stay keep their selection, focus and place on the screen.</summary>
    public void Show(IReadOnlyList<CanIdRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        for (int i = 0; i < rows.Count; i++)
        {
            while (i < _items.Count && _items[i].Row.Key != rows[i].Key && !rows.Skip(i).Any(r => r.Key == _items[i].Row.Key))
            {
                _items.RemoveAt(i);
            }

            if (i < _items.Count && _items[i].Row.Key == rows[i].Key)
            {
                _items[i].Update(rows[i]);
            }
            else
            {
                _items.Insert(i, new CanIdTableItem(rows[i]));
            }
        }

        while (_items.Count > rows.Count)
        {
            _items.RemoveAt(_items.Count - 1);
        }
    }

    private void IdSelected(object sender, SelectionChangedEventArgs e)
    {
        if (IdGrid.SelectedItem is CanIdTableItem item)
        {
            Selected?.Invoke(item.Row.Key);
        }
    }
}
