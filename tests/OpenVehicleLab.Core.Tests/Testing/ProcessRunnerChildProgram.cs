using System.Globalization;

namespace OpenVehicleLab.Core.Tests.Testing;

/// <summary>
/// Deterministic cross-platform .NET child process entry point used by <see cref="TestProcessRunnerTests"/>.
/// </summary>
public static class ProcessRunnerChildProgram
{
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
        {
            return 2;
        }

        switch (args[0])
        {
            case "stdio":
                Console.Out.Write("hello-out");
                Console.Error.Write("hello-err");
                return 0;

            case "flood":
            {
                string chunk = new('X', 1024);
                Task stdoutTask = Task.Run(() =>
                {
                    for (int i = 0; i < 160; i++)
                    {
                        Console.Out.WriteLine(chunk);
                    }
                });
                Task stderrTask = Task.Run(() =>
                {
                    for (int i = 0; i < 160; i++)
                    {
                        Console.Error.WriteLine(chunk);
                    }
                });
                Task.WaitAll(stdoutTask, stderrTask);
                return 0;
            }

            case "hang":
            {
                if (args.Length < 2)
                {
                    return 2;
                }

                File.WriteAllText(
                    args[1],
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
                );
                Console.Out.WriteLine("READY");
                Console.Out.Flush();
                Thread.Sleep(TimeSpan.FromSeconds(60));
                return 0;
            }

            case "echo-args":
            {
                for (int i = 1; i < args.Length; i++)
                {
                    Console.Out.WriteLine($"<{args[i]}>");
                }

                return 0;
            }

            default:
                return 2;
        }
    }
}
