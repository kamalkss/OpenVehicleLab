namespace OpenVehicleLab.Protocol.Integrity;

/// <summary>
/// Portable CRC-32C (Castagnoli, reflected polynomial 0x82F63B78).
/// Integrity check only — not cryptographic authentication.
/// Known-answer test: Compute("123456789"u8) == 0xE3069283.
/// </summary>
public static class Crc32C
{
    private const uint PolynomialReflected = 0x82F63B78U;

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFU;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1U) != 0U
                    ? (crc >> 1) ^ PolynomialReflected
                    : crc >> 1;
            }
        }

        return crc ^ 0xFFFFFFFFU;
    }
}
