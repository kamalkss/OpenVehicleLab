using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Built-in offline synthetic ELM/STN adapter transcript scenario exercising initialization, parameter discovery,
/// multiple responding ECUs, valid zero values, missing (NO DATA), malformed replies, and stored/pending DTCs.
/// Clearly synthetic for software verification; never claims real adapter or vehicle behavior.
/// </summary>
public static class SyntheticElmTranscriptScenario
{
    public static ScriptedElmTransport CreateDefaultTransport(int chunkSize = 9, TimeSpan? chunkDelay = null)
    {
        int rpmPollCount = 0;
        int trimPollCount = 0;
        return new ScriptedElmTransport((cmd, _) =>
        {
            if (cmd.Equals("ATZ", StringComparison.OrdinalIgnoreCase))
            {
                return "ATZ\r\rOBDLink EX (SYNTHETIC SIMULATOR) r1.0\r>";
            }

            if (cmd is "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0")
            {
                return $"{cmd}\rOK\r>";
            }

            if (cmd.Equals("ATDPN", StringComparison.OrdinalIgnoreCase))
            {
                return "A6\r>";
            }

            if (cmd.Equals("0100", StringComparison.OrdinalIgnoreCase))
            {
                return "SEARCHING...\r7E8 06 41 00 98 3B A0 11 00\r7E9 06 41 00 98 18 00 00 00\r>";
            }

            if (cmd.Equals("0120", StringComparison.OrdinalIgnoreCase))
            {
                return "7E8 06 41 20 80 02 00 01 00\r>";
            }

            if (cmd.Equals("0140", StringComparison.OrdinalIgnoreCase))
            {
                return "7E8 06 41 40 40 00 00 00 00\r>";
            }

            if (cmd.Equals("03", StringComparison.OrdinalIgnoreCase))
            {
                // Single frame 2 stored DTCs from 7E8: P0171, P0301
                return "7E8 06 43 02 01 71 03 01 00\r>";
            }

            if (cmd.Equals("07", StringComparison.OrdinalIgnoreCase))
            {
                // Pending DTC from 7E9: P0700
                return "7E9 04 47 01 07 00 00 00 00\r>";
            }

            if (cmd.Equals("0A", StringComparison.OrdinalIgnoreCase))
            {
                return "NO DATA\r>";
            }

            if (cmd.Equals("010C", StringComparison.OrdinalIgnoreCase))
            {
                int tick = Interlocked.Increment(ref rpmPollCount);
                // Step through valid 0 rpm on tick 2, normal idle/cruise on others
                int rpmRaw = (tick % 4) switch
                {
                    1 => 820 * 4,
                    2 => 0,          // Valid zero RPM
                    3 => 1650 * 4,
                    _ => 2100 * 4,
                };
                return string.Create(CultureInfo.InvariantCulture, $"7E8 04 41 0C {(rpmRaw >> 8) & 0xFF:X2} {rpmRaw & 0xFF:X2} 00 00 00\r>");
            }

            if (cmd.Equals("0105", StringComparison.OrdinalIgnoreCase))
            {
                int ect = 82 + 40; // 82 degC
                return string.Create(CultureInfo.InvariantCulture, $"7E8 03 41 05 {ect:X2} 00 00 00 00\r>");
            }

            if (cmd.Equals("010D", StringComparison.OrdinalIgnoreCase))
            {
                return "7E8 03 41 0D 00 00 00 00 00\r>"; // Valid 0 km/h
            }

            if (cmd.Equals("0106", StringComparison.OrdinalIgnoreCase))
            {
                int trimTick = Interlocked.Increment(ref trimPollCount);
                // Intentional malformed hex every 3rd poll to prove faulted quality without crashing session
                if ((trimTick % 3) == 2)
                {
                    return "7E8 03 41 06 ZZ 00\r>";
                }

                return "7E8 03 41 06 90 00 00 00 00\r>"; // +12.5%
            }

            if (cmd.Equals("0142", StringComparison.OrdinalIgnoreCase))
            {
                // Missing/unsupported simulation for PID 42
                return "NO DATA\r>";
            }

            if (cmd.Equals("0110", StringComparison.OrdinalIgnoreCase))
            {
                return "7E8 04 41 10 01 90 00 00 00\r>"; // 4.00 g/s
            }

            return "NO DATA\r>";
        }, chunkSize, chunkDelay);
    }
}
