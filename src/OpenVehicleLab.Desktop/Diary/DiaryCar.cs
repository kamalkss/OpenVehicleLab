namespace OpenVehicleLab.Desktop.Diary;

/// <param name="Id">The profile ID under which the entries are stored.</param>
internal sealed record DiaryCar(string Id, string Name)
{
    public override string ToString() => Name;
}
