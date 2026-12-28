using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Tests.Diagnostics.CarFiles;

/// <summary>A car file is information only, and one mistake refuses the whole file with a plain reason.</summary>
[TestFixture]
public sealed class CarFileLoaderTests
{
    private const string Lexus = "lexus-is250-2011";
    private const string Source = """{"id":"s","publisher":"P","title":"T","document":"D","read":"2026-12-24"}""";

    [Test]
    public void ACarFileIsRead()
    {
        CarFileResult<CarDescription> result = CarFileLoader.LoadCar(Car("""{"name":"engine","value":"X1","status":"expected","sources":["s"]}"""), Lexus);

        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.Value!.Fact("engine"), Is.EqualTo("X1"));
        Assert.That(result.Value.Fact("market"), Is.Null);
        Assert.That(result.Value.Facts[0].Status, Is.EqualTo(CarFactStatus.Expected));
        Assert.That(result.Value.Facts[0].Sources.Single().Publisher, Is.EqualTo("P"));
    }

    [TestCase("""{"name":"request","value":"0902","status":"expected","sources":["s"]}""", "'request' is not a known fact")]
    [TestCase("""{"name":"engine","value":"X","status":"verified","sources":["s"]}""", "status must be")]
    [TestCase("""{"name":"engine","value":"X","status":"expected","sources":[]}""", "a source is missing")]
    [TestCase("""{"name":"engine","value":"X","status":"expected","sources":["other"]}""", "'other' is not in the list")]
    [TestCase("""{"name":"engine","value":" ","status":"expected","sources":["s"]}""", "value must be text")]
    [TestCase("""{"name":"engine","value":"X","status":"expected","sources":["s"],"blocked":false}""", "'blocked' is not a known name")]
    public void AWrongFactRefusesTheCarFile(string fact, string reason) => Refused(CarFileLoader.LoadCar(Car(fact), Lexus), reason);

    [TestCase("\"protocolCommand\":\"ATSP6\"")]
    [TestCase("\"requests\":[\"0902\"]")]
    [TestCase("\"isVerified\":true")]
    [TestCase("\"blocked\":false")]
    [TestCase("\"limits\":[]")]
    public void ACarFileCannotSayHowTheCarIsRead(string addition)
    {
        Refused(CarFileLoader.LoadCar(Car(string.Empty).Replace("\"facts\"", addition + ",\"facts\"", StringComparison.Ordinal), Lexus), "is not a known name");
        Refused(CarFileLoader.LoadMyCar($$"""{"formatVersion":"ovl.my-car.v1","car":"{{Lexus}}",{{addition}}}""", Lexus), "is not a known name");
    }

    [Test]
    public void AFileOfAnotherCarIsRefused() => Refused(CarFileLoader.LoadCar(Car(string.Empty), "honda-crv-2015"), "\"car\": \"honda-crv-2015\"");

    [TestCase("P1604", "no meaning that is the same for every car")]
    [TestCase("P0171X", "is not a fault code")]
    [TestCase("P0G71", "is not a fault code")]
    public void CommonFaultsHoldOnlyStandardCodes(string code, string reason) => Refused(CarFileLoader.LoadFaults(Faults("common", code), "common"), reason);

    [Test]
    public void ACarMayExplainAMakersCode() => Assert.That(CarFileLoader.LoadFaults(Faults(Lexus, "P1604"), Lexus).Errors, Is.Empty);

    [Test]
    public void ACodeGivenTwiceIsRefused() => Refused(CarFileLoader.LoadFaults(Faults("common", "P0171", "P0171"), "common"), "'P0171' is given twice");

    [Test]
    public void AMeaningOfASensorNeedsASource()
    {
        const string Text = """{"formatVersion":"ovl.car-sensors.v1","car":"common","sources":[],"sensors":[{"id":"obd.x","name":"X","group":"G"$}]}""";
        Assert.That(CarFileLoader.LoadSensors(Text.Replace("$", string.Empty, StringComparison.Ordinal), "common").Errors, Is.Empty);
        Refused(CarFileLoader.LoadSensors(Text.Replace("$", ",\"meaning\":\"M\"", StringComparison.Ordinal), "common"), "a source is missing");
    }

    [Test]
    public void YourOwnNotesAreRead()
    {
        MyCarNotes notes = CarFileLoader.LoadMyCar(
            """{"formatVersion":"ovl.my-car.v1","car":"lexus-is250-2011","notes":"Two\nlines","faults":[{"code":"p1604","note":"After a flat battery"}],"sensors":[{"id":"obd.coolant_temp","note":"Slow"}]}""",
            Lexus).Value!;

        Assert.That(notes.Notes, Is.EqualTo("Two\nlines"));
        Assert.That(notes.ForFault("P1604"), Is.EqualTo("After a flat battery"));
        Assert.That(notes.ForFault("P0171"), Is.Null);
        Assert.That(notes.ForSensor("obd.coolant_temp"), Is.EqualTo("Slow"));
    }

    [TestCase("", "The file is empty.")]
    [TestCase("{\n\"car\": ,", "(line 2)")]
    [TestCase("[]", "must be a JSON object")]
    [TestCase("""{"formatVersion":"ovl.my-car.v2","car":"lexus-is250-2011"}""", "formatVersion must be")]
    [TestCase("""{"formatVersion":"ovl.my-car.v1"}""", "car is missing")]
    [TestCase("""{"formatVersion":"ovl.my-car.v1","car":7}""", "car must be text")]
    [TestCase("""{"formatVersion":"ovl.my-car.v1","car":"lexus-is250-2011","notes":"a","notes":"b"}""", "'notes' is given twice")]
    [TestCase("""{"formatVersion":"ovl.my-car.v1","car":"lexus-is250-2011","faults":{}}""", "faults must be a list")]
    [TestCase("""{"formatVersion":"ovl.my-car.v1","car":"lexus-is250-2011","faults":[{"code":"P0171"}]}""", "Fault 1: note is missing")]
    [TestCase("""{"formatVersion":"ovl.my-car.v1","car":"lexus-is250-2011","notes":"a\u0007b"}""", "cannot be shown")]
    public void AWrongOwnFileSaysWhatIsWrong(string json, string reason) => Refused(CarFileLoader.LoadMyCar(json, Lexus), reason);

    [Test]
    public void ALargeOrStrangeOwnFileIsRefusedWithoutItsFolder()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-secret-folder").FullName;
        try
        {
            string file = Path.Combine(folder, "my-car.json");
            Refused(CarFileLoader.LoadMyCarFile(file, Lexus), "could not be read");
            File.WriteAllBytes(file, new byte[CarFileLoader.MaxMyCarBytes + 1]);
            Refused(CarFileLoader.LoadMyCarFile(file, Lexus), "larger than 256 KiB");
            File.WriteAllBytes(file, [0x7B, 0xFF, 0xFE]);
            Refused(CarFileLoader.LoadMyCarFile(file, Lexus), "not UTF-8");
            File.WriteAllText(file, """{"formatVersion":"ovl.my-car.v1","car":"lexus-is250-2011"}""", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Assert.That(CarFileLoader.LoadMyCarFile(file, Lexus).Errors, Is.Empty, "Notepad may add a mark at the start");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Refused<T>(CarFileResult<T> result, string reason)
        where T : class
    {
        Assert.That(result.Value, Is.Null);
        Assert.That(string.Join(" ", result.Errors), Does.Contain(reason).And.Not.Contain("ovl-secret-folder"));
    }

    private static string Car(string facts) =>
        $$"""{"formatVersion":"ovl.car.v1","car":"{{Lexus}}","name":"N","manufacturer":"M","model":"O","modelYear":2011,"sources":[{{Source}}],"facts":[{{facts}}]}""";

    private static string Faults(string car, params string[] codes) =>
        $$"""{"formatVersion":"ovl.car-faults.v1","car":"{{car}}","version":"v","reviewStatus":"r","sources":[{{Source}}],"faults":[{{string.Join(",", codes.Select(static c => $$"""{"code":"{{c}}","title":"T","meaning":"M","scope":"S","sources":["s"]}"""))}}]}""";
}
