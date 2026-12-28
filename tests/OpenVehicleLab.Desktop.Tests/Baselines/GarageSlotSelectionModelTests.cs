using NUnit.Framework;
using OpenVehicleLab.Desktop.Baselines;

namespace OpenVehicleLab.Desktop.Tests.Baselines;

[TestFixture]
public sealed class GarageSlotSelectionModelTests
{
    [TestCase("1HGCM82633A004352")]
    [TestCase("1HGCM826-33A004352")]
    [TestCase("1HGCM_82633A_004352")]
    [TestCase("my car")]
    public void ALabelThatMayNotBeStoredIsRefusedWithTheReason(string label)
    {
        var model = new GarageSlotSelectionModel();

        bool accepted = model.Edit(label);

        Assert.That(accepted, Is.False);
        Assert.That(model.SlotId, Is.Null);
        Assert.That(model.Problem, Is.Not.Null.And.Not.Empty);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void NoLabelIsFineForOneCar(string? label)
    {
        var model = new GarageSlotSelectionModel();

        Assert.That(model.Edit(label), Is.True);
        Assert.That((model.SlotId, model.Problem), Is.EqualTo(((string?)null, (string?)null)));
    }

    [Test]
    public void AGoodLabelIsTrimmedAndAnnounced()
    {
        var model = new GarageSlotSelectionModel();
        int changes = 0;
        model.Changed += (_, _) => changes++;

        model.Edit(" blue-civic ");

        Assert.That((model.SlotId, changes), Is.EqualTo(("blue-civic", 1)));
    }
}
