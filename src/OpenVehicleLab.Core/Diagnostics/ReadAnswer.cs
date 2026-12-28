namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>What came back for one question to the car. The same question can be answered once and fail another time.</summary>
[Flags]
public enum ReadAnswer : byte
{
    NotAsked = 0,
    Answered = 1,
    NoAnswer = 2,

    /// <summary>The car answered that it does not have this item.</summary>
    NotOffered = 4,

    /// <summary>The car refused for another reason.</summary>
    Refused = 8,
    Damaged = 16,
}
