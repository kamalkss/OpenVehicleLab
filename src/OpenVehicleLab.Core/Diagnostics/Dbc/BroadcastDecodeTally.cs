namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>What happened to every record while decoding, so that nothing is left out silently.</summary>
public sealed class BroadcastDecodeTally
{
    /// <summary>Data frames with a matching definition.</summary>
    public long DecodedFrames { get; internal set; }

    /// <summary>Data frames whose length or identifier type does not fit the definition. Their samples are invalid.</summary>
    public long MismatchedFrames { get; internal set; }

    /// <summary>Data frames the file says nothing about.</summary>
    public long UnknownFrames { get; internal set; }

    /// <summary>Remote requests and error frames. They carry no data to decode.</summary>
    public long FramesWithoutData { get; internal set; }

    /// <summary>Raw CAN records that could not be read.</summary>
    public long UnreadableRecords { get; internal set; }

    /// <summary>Recorded losses. Values before and after one are not continuous.</summary>
    public long GapRecords { get; internal set; }

    /// <summary>Everything else, such as diagnostic replies.</summary>
    public long OtherRecords { get; internal set; }
}
