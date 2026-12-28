using System.IO;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Desktop.CarFiles;

/// <summary>The folder with the person's own files, one folder per car. The app only ever adds the two example files.</summary>
internal sealed class MyCarFolder(string root)
{
    public const string NotesFile = "my-car.json";
    public const string LimitsFile = "limits.json";
    private const string HelpFile = "HOW-TO.txt";

    public static MyCarFolder ForThisUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenVehicleLab-car-workspace", "cars"));

    /// <summary>The person's notes, the reasons why their file was refused, or null when there is no file.</summary>
    public CarFileResult<MyCarNotes>? LoadNotes(string car)
    {
        string file = Path.Combine(root, car, NotesFile);
        return File.Exists(file) ? CarFileLoader.LoadMyCarFile(file, car) : null;
    }

    /// <summary>Where the person's own cited limits for this car would be.</summary>
    public string LimitsPath(string car) => Path.Combine(root, car, LimitsFile);

    /// <summary>Makes the folder of a car, with an empty file to fill in and a short help. Existing files stay as they are.</summary>
    public string Prepare(CarDescription car)
    {
        string folder = Path.Combine(root, car.Id);
        Directory.CreateDirectory(folder);
        WriteNew(Path.Combine(folder, NotesFile), $$"""
            {
              "formatVersion": "{{CarFileLoader.MyCarFormat}}",
              "car": "{{car.Id}}",
              "faults": [],
              "sensors": []
            }

            """);
        WriteNew(Path.Combine(folder, HelpFile), $$"""
            Your own notes about the {{car.Name}}

            Write in {{NotesFile}} with Notepad. The app shows your words as "Your own note", below its own text.
            The file stays on this PC. Do not write the VIN or the number plate in it.

            Example:

            {
              "formatVersion": "{{CarFileLoader.MyCarFormat}}",
              "car": "{{car.Id}}",
              "notes": "New battery in May.",
              "faults": [
                { "code": "P0171", "note": "Came back after the air filter change." }
              ],
              "sensors": [
                { "id": "obd.coolant_temp", "note": "Needs about 10 minutes to get warm." }
              ]
            }

            Each part except formatVersion and car can be left out. Put a comma between two items, but not after the last one.
            After you save the file, press "Read my files again" in the app.

            {{LimitsFile}} is optional. "Edit limits..." in the app writes it for you. It holds limits from a source you can name, such as a repair manual, in the format
            ovl.rule-thresholds.v1. Checks that need such a limit are off without it.

            The shape of {{LimitsFile}}. This is only a skeleton: replace every part in <angle brackets>, and write the value
            as a plain number without quotes. Every limit needs a real source and citation from this car's own manual.
            As long as a part is left as it is, the app refuses the whole file.

            {
              "formatVersion": "{{RuleThresholdPackLoader.FormatVersion}}",
              "thresholds": [
                {
                  "ruleId": "<name of the check>",
                  "thresholdName": "<name of the limit>",
                  "value": "<number from the manual>",
                  "unit": "<unit>",
                  "source": "<who published it>",
                  "citation": "<document and page>"
                }
              ]
            }

            Save it as {{LimitsFile}} in this folder, then press "Read my files again" in the app.

            """);
        return folder;
    }

    private static void WriteNew(string file, string text)
    {
        if (!File.Exists(file))
        {
            File.WriteAllText(file, text.ReplaceLineEndings());
        }
    }
}
