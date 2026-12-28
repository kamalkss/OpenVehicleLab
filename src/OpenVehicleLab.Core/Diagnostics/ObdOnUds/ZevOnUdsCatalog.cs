using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.ObdOnUds;

/// <summary>
/// SAE J1979-3 (ZEVonUDS) identifiers. None is listed: no byte length or scaling of one beyond the shared 0xF4xx range
/// (see <see cref="ObdOnUdsDidMapper"/>) has been confirmed from a source this project can cite. Add one only with its
/// document and section.
/// </summary>
public static class ZevOnUdsCatalog
{
    public static string DescribeUndecoded(ushort identifier) =>
        string.Create(CultureInfo.InvariantCulture, $"Unknown: no confirmed meaning for identifier 0x{identifier:X4}; its bytes are kept as received.");
}
