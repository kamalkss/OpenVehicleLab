using OpenVehicleLab.Core;

namespace OpenVehicleLab.Cli.Commands;

internal static class HelpCommand
{
    public static void WriteUsage(TextWriter output, ProductInfo info)
    {
        output.WriteLine(info.Name);
        output.WriteLine();
        output.WriteLine(info.Summary);
        output.WriteLine();
        output.WriteLine("Usage:");
        output.WriteLine("  ovl [--help | -h]");
        output.WriteLine("  ovl preview --scenario <id> [--seed <u64>]");
        output.WriteLine("  ovl simulate --scenario <id> --workspace <path> [--seed <u64>] [--session <id>] [--batch-size <n>]");
        output.WriteLine("  ovl acquire --port <COMn> --workspace <path> [--session <id>]");
        output.WriteLine("  ovl acquire-can --port <COMn> --bitrate <125000|250000|500000|1000000> --workspace <path> [--bus-id <1..255>] [--duration <seconds>] [--session <id>]");
        output.WriteLine("  ovl listen-reader --port <COMn> --workspace <path> [--duration <seconds>] [--session <id>]");
        output.WriteLine("  ovl diagnose [--workspace <path> --session <id>] [--dtc <code>] [--fixture <path> [--case <case-id>]]");
        output.WriteLine("  ovl inspect --workspace <path> --session <id> [--require-complete]");
        output.WriteLine("  ovl replay --workspace <path> --session <id> [--digest] [--decoder <v1|v2>] [--require-complete]");
        output.WriteLine("  ovl export --workspace <path> --session <id> --format <csv|sqlite> --output <path> [--decoder <v1|v2>] [--require-complete]");
        output.WriteLine("  ovl export-can --workspace <path> --session <id> --output <new folder> [--require-complete]");
        output.WriteLine("  ovl summary --workspace <path> --session <id>");
        output.WriteLine("  ovl case export --workspace <dir> --session <id> --out <file.ovlcase.zip> [--limits <file>]");
        output.WriteLine("  ovl case verify <file.ovlcase.zip> [--expected-manifest-sha256 <hex>]");
        output.WriteLine("  ovl discover can --workspace <dir> --session <id> [--min-r2 <decimal>] [--max-candidates <int>] [--out <json>]");
        output.WriteLine("  ovl discover isotp --workspace <dir> --session <id> [--min-r2 <decimal>] [--out <json>]");
        output.WriteLine("  ovl obdb import --in <signalset.json> --make <maker> --model <model> [--year <yyyy>] --out <pack.v2.json>");
        output.WriteLine("  ovl obdb verify-anchor --pack <pack.v2.json> --workspace <dir> --session <id> --signal <signalId> --anchor <obdSignalId> --calid <calid> [--out <promoted.v2.json>]");
        output.WriteLine();
        output.WriteLine("Commands:");
        output.WriteLine("  preview       Run a bounded in-memory synthetic evidence preview (no database).");
        output.WriteLine("  simulate      Record a synthetic scenario durably into a local SQLite workspace.");
        output.WriteLine("  acquire       Acquire one bounded synthetic session from an explicitly selected Windows USB serial port.");
        output.WriteLine("  acquire-can   Acquire passive listen-only CAN frames (OVL-WIRE-1 v1.1, Gate G1 bench) from a Windows USB serial port.");
        output.WriteLine("  listen-reader Record what the car reader board hears on the desk bench. It asks for nothing.");
        output.WriteLine("  diagnose      Investigate manual DTCs and offline diagnostic response fixtures (no hardware).");
        output.WriteLine("  inspect       Inspect a durable SQLite session in strictly read-only mode.");
        output.WriteLine("  replay        Replay a terminal SQLite session deterministically and compute canonical digests.");
        output.WriteLine("  export        Export a terminal SQLite session as formula-safe CSV + manifest or a consistent SQLite snapshot.");
        output.WriteLine("  export-can    Export the raw CAN frames of a finished session as CSV files for the SavvyCAN program.");
        output.WriteLine("  summary       Print a recording summary that is safe to send to someone else.");
        output.WriteLine("  case          Write a recording as a checkable case archive, or check such an archive.");
        output.WriteLine("  discover      Guess from a saved recording which bytes move like a standard reading (unverified).");
        output.WriteLine("  obdb          Import your own OBDb signalset as level 0 candidates, or check one against a recording.");
        output.WriteLine();
        output.WriteLine("Options:");
        output.WriteLine("  -h, --help    Show help information.");
        output.WriteLine();
        output.WriteLine("Current stage:");
        output.WriteLine($"  {info.Stage}");
    }
}
