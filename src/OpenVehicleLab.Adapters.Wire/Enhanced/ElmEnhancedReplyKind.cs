namespace OpenVehicleLab.Adapters.Wire.Enhanced;

internal enum ElmEnhancedReplyKind
{
    /// <summary>A whole reply from the module that was asked, to the question that was asked.</summary>
    Answer,

    /// <summary>The adapter heard nothing.</summary>
    Silent,

    /// <summary>The module asked to be waited for and nothing followed.</summary>
    Pending,

    /// <summary>Something arrived that is cut off, from elsewhere or for another question. None of it is used.</summary>
    Unreadable,
}
