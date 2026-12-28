namespace OpenVehicleLab.Desktop.Can;

/// <summary>How one data byte differs from the frame before with the same bus and identifier. A change is not a fault.</summary>
public enum CanByteChange
{
    /// <summary>There is no earlier frame to compare with.</summary>
    First = 0,
    Unchanged = 1,
    Increased = 2,
    Decreased = 3,

    /// <summary>The frame before was shorter and did not have this byte.</summary>
    Added = 4,
}
