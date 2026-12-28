using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

/// <summary>
/// Validated sample measurement enforcing the quality truth table:
/// Valid requires a value; Missing/Invalid/Error/Timeout forbid a value; Unsupported cannot carry a Valid measurement.
/// <para>
/// Unit contract (F-C1): the persisted unit is an identifier ([A-Za-z0-9._:/-]) and is part of canonical evidence bytes,
/// so percent is spelled <c>pct</c> here. The display spelling <c>%</c> is used only by OBD catalog/decoded measurements;
/// <c>CsvSignalMapper.NormalizeUnit</c> and the session comparer bridge the two. Do not widen the identifier alphabet.
/// </para>
/// </summary>
public sealed record SampleMeasurement
{
    public SampleMeasurement(
        string signalId,
        CapabilityAvailability availability,
        SampleValidity validity,
        string? unit,
        FixedPointValue? value
    )
    {
        SignalId = DomainValidation.ValidateIdentifier(signalId, nameof(signalId));
        Availability = DomainValidation.ValidateDefinedEnum(availability, nameof(availability));
        Validity = DomainValidation.ValidateDefinedEnum(validity, nameof(validity));
        if (unit == "%")
        {
            throw new ArgumentException(
                "Unit '%' is not a persisted unit identifier; use 'pct' (see CsvSignalMapper.NormalizeUnit).",
                nameof(unit)
            );
        }

        Unit = DomainValidation.ValidateOptionalIdentifier(unit, nameof(unit));
        if (value.HasValue && !value.Value.IsInitialized)
        {
            throw new ArgumentException(
                "FixedPointValue must be explicitly constructed, not default(FixedPointValue).",
                nameof(value)
            );
        }

        if (
            Availability
                is CapabilityAvailability.Unsupported
                    or CapabilityAvailability.NotApplicable
            && Validity == SampleValidity.Valid
        )
        {
            throw new ArgumentException(
                $"Capability availability '{Availability}' cannot produce a Valid sample measurement.",
                nameof(validity)
            );
        }

        if (Validity == SampleValidity.Valid && !value.HasValue)
        {
            throw new ArgumentException(
                "A Valid sample measurement must include a FixedPointValue.",
                nameof(value)
            );
        }

        if (Validity != SampleValidity.Valid && value.HasValue)
        {
            throw new ArgumentException(
                $"Non-valid sample measurement ('{Validity}') must not carry a numeric value sentinel.",
                nameof(value)
            );
        }

        Value = value;
    }

    public string SignalId { get; }
    public CapabilityAvailability Availability { get; }
    public SampleValidity Validity { get; }
    public string? Unit { get; }
    public FixedPointValue? Value { get; }
}
