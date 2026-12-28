using NUnit.Framework;
using OpenVehicleLab.Protocol.Integrity;

namespace OpenVehicleLab.Protocol.Tests.Integrity;

[TestFixture]
public sealed class Crc32CTests
{
    [Test]
    public void EmptyInputProducesZero()
    {
        Assert.That(Crc32C.Compute([]), Is.EqualTo(0x00000000U));
    }

    [Test]
    public void StandardKnownAnswerTestMatchesCastagnoliVector()
    {
        Assert.That(Crc32C.Compute("123456789"u8), Is.EqualTo(0xE3069283U));
    }

    [Test]
    public void SingleBitFlipChangesCrc()
    {
        byte[] data = "123456789"u8.ToArray();
        uint original = Crc32C.Compute(data);
        data[4] ^= 0x01;
        uint mutated = Crc32C.Compute(data);
        Assert.That(mutated, Is.Not.EqualTo(original));
    }
}
