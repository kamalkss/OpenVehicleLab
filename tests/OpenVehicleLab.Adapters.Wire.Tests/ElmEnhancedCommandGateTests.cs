using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>The last check before text leaves for an ELM adapter on a link that reads other modules (gate G4).</summary>
[TestFixture]
public sealed class ElmEnhancedCommandGateTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Engine = ["ATSP6", "ATSH 7E0", "ATCRA 7E8"];
    private static readonly string[] Tpms = ["ATSP6", "ATSH 750", "ATCRA 758", "ATCEA 2A"];
    private static readonly string[] Honda = ["ATSP7", "ATCP 18", "ATSH DA10F1", "ATCRA 18DAF110"];

    private static ElmEnhancedCommandGate Gate(params string[] before)
    {
        var gate = new ElmEnhancedCommandGate(() => Now, Now.AddMinutes(1));
        foreach (string command in before)
        {
            gate.Encode(command + "\r");
        }

        return gate;
    }

    [TestCase("ATZ")]
    [TestCase("ATE0")]
    [TestCase("ATL0")]
    [TestCase("ATS0")]
    [TestCase("ATH1")]
    [TestCase("ATAL")]
    [TestCase("ATCAF1")]
    [TestCase("ATRV")]
    [TestCase("ATSTFF")]
    [TestCase("ATSP6")]
    [TestCase("ATSP7")]
    [TestCase("ATSP8")]
    [TestCase("ATSP9")]
    [TestCase("ATCEA")]
    public void TheFixedSetupPasses(string command)
    {
        Assert.That(Gate().Encode(command + "\r"), Has.Length.EqualTo(command.Length + 1));
    }

    [TestCase("010C")]
    [TestCase("0105")]
    [TestCase("0904")]
    [TestCase("090A")]
    [TestCase("03")]
    [TestCase("07")]
    public void TheListedStandardReadsPassToTheEngineModuleOnly(string command)
    {
        Assert.DoesNotThrow(() => Gate(Engine).Encode(command + "\r"));
        Assert.Throws<InvalidOperationException>(() => Gate("ATSP6").Encode(command + "\r"), "no module set means 7DF");
        Assert.Throws<InvalidOperationException>(() => Gate(Tpms).Encode(command + "\r"));
    }

    [Test]
    public void ReadsPassOnlyOnceAModuleIsFullyAddressed()
    {
        Assert.DoesNotThrow(() => Gate(Engine).Encode("1902FF\r"));
        Assert.DoesNotThrow(() => Gate(Engine).Encode("2101\r"));
        Assert.DoesNotThrow(() => Gate(Tpms).Encode("2230A1\r"));
        Assert.DoesNotThrow(() => Gate(Honda).Encode("1904C00100FF\r"));
        Assert.DoesNotThrow(() => Gate("ATSP9", "ATCP 18", "ATSH DA28F1", "ATCRA 18DAF128").Encode("222610\r"));

        // Without a module set, an ELM327 asks every module at once on 7DF.
        Assert.Throws<InvalidOperationException>(() => Gate("ATSP6").Encode("1902FF\r"));
        Assert.Throws<InvalidOperationException>(() => Gate("ATSP6", "ATSH 7E0").Encode("1902FF\r"));
        Assert.Throws<InvalidOperationException>(() => Gate([.. Engine, "ATZ"]).Encode("1902FF\r"));
        Assert.Throws<InvalidOperationException>(() => Gate([.. Engine, "ATSP8"]).Encode("1902FF\r"));
    }

    [TestCase("ATSP0")]
    [TestCase("ATSPA6")]
    [TestCase("ATMA")]
    [TestCase("ATSH 780")]
    [TestCase("ATSH 7DF")]
    [TestCase("ATSH 100")]
    [TestCase("ATSH DA53F1")]
    [TestCase("ATCRA 7E9")]
    [TestCase("ATCEA 2A")]
    [TestCase("04")]
    [TestCase("14FFFFFF")]
    [TestCase("1003")]
    [TestCase("1101")]
    [TestCase("2701")]
    [TestCase("2E100000")]
    [TestCase("2F100003")]
    [TestCase("31010203")]
    [TestCase("34004410")]
    [TestCase("3601")]
    [TestCase("37")]
    [TestCase("3E00")]
    [TestCase("0100")]
    [TestCase("0902")]
    [TestCase("22F190")]
    [TestCase("22F802")]
    [TestCase("1902ff")]
    [TestCase("19 02 FF")]
    public void EverythingElseIsRefused(string command)
    {
        Assert.Throws<InvalidOperationException>(() => Gate(Engine).Encode(command + "\r"));
    }

    [TestCase("ATSH DA53F1")]
    [TestCase("ATSH DAB0F1")]
    [TestCase("ATSH DA10F2")]
    [TestCase("ATSH 7E0")]
    [TestCase("ATCRA 18DAF128")]
    [TestCase("ATCEA 2A")]
    [TestCase("ATCP 19")]
    public void A29BitLinkTakesOnlyMatchingAddresses(string command)
    {
        Assert.Throws<InvalidOperationException>(() => Gate(Honda).Encode(command + "\r"));
    }

    [TestCase("1902FF")]
    [TestCase("1902FF\r04\r")]
    [TestCase("1902FF\n\r")]
    [TestCase("1902FF\r\r")]
    [TestCase("ATZ\r\n")]
    [TestCase("19\002FF\r")]
    [TestCase("\r")]
    public void OnlyOneLineWithOneCarriageReturnIsAccepted(string text)
    {
        Assert.Throws<InvalidOperationException>(() => Gate(Engine).Encode(text));
    }

    [Test]
    public void TheExtraAddressByteMustBeClearedBeforeAnotherModuleIsAddressed()
    {
        ElmEnhancedCommandGate gate = Gate(Tpms);

        Assert.Throws<InvalidOperationException>(() => gate.Encode("ATSH 7E0\r"));
        gate.Encode("ATSP8\r");
        Assert.Throws<InvalidOperationException>(() => gate.Encode("ATSH 7E0\r"), "a protocol change does not clear it");
        gate.Encode("ATCEA\r");
        Assert.DoesNotThrow(() => gate.Encode("ATSH 7E0\r"));
    }

    [Test]
    public void NothingPassesAfterThePermittedTime()
    {
        var gate = new ElmEnhancedCommandGate(() => Now, Now);

        Assert.Throws<IOException>(() => gate.Encode("ATZ\r"));
    }
}
