using System.Threading.Channels;
using OpenVehicleLab.Core.Assembly;

namespace OpenVehicleLab.Core.Recording;

internal sealed record AdmittedItem(
    RegisteredClockSegment? ClockSegment,
    AssembledRecord? Record,
    long ReservedBytes
);
