using System.Text;
using OpenVehicleLab.Mcp;

bool includeModuleIdentity = args.Length == 3 && args[2] == "--include-module-identity";
if (args is not ["--workspace", var workspace, ..] || args.Length != (includeModuleIdentity ? 3 : 2))
{
    Console.Error.WriteLine("Usage: ovl-mcp --workspace <folder with saved recordings> [--include-module-identity]");
    return 2;
}

var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var input = new StreamReader(Console.OpenStandardInput(), utf8);
using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { NewLine = "\n" };
await new McpServer(new SessionReader(workspace, includeModuleIdentity)).RunAsync(input, output, CancellationToken.None);
return 0;
