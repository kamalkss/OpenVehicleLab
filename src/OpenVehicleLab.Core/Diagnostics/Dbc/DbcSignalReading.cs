using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Value of one signal in one frame.</summary>
/// <param name="Validity">
/// <see cref="SampleValidity.Invalid"/> when the frame does not fit the definition; every value is then null, never zero.
/// <see cref="SampleValidity.Error"/> when the raw number was read but scaling it overflowed.
/// </param>
/// <param name="EnumLabel">Text for the raw value, or null when the file names none for it.</param>
/// <param name="OutOfDeclaredRange">True when the value is outside the declared range. The value itself is never clipped.</param>
public readonly record struct DbcSignalReading(
    SampleValidity Validity,
    Int128? RawInteger,
    decimal? PhysicalValue,
    string? EnumLabel,
    bool OutOfDeclaredRange);
