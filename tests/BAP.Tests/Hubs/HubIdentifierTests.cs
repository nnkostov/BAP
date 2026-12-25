using BAP.Ble;
using BAP.Ble.Protocol;
using BAP.Core.Enums;

namespace BAP.Tests.Hubs;

public class HubIdentifierTests
{
    [Theory]
    [InlineData(0x40, HubType.BoostMoveHub)]
    [InlineData(0x41, HubType.PoweredUpHub)]
    [InlineData(0x42, HubType.PoweredUpRemote)]
    public void LegoHubs_AreToldApartByManufacturerData(byte systemType, HubType expected) =>
        Assert.Equal(expected, HubIdentifier.Identify("", [GattConstants.Lpf2Service], [0x00, systemType]));

    [Fact]
    public void LegoHub_WithoutManufacturerData_IsNotGuessed() =>
        Assert.Null(HubIdentifier.Identify("HUB NO.4", [GattConstants.Lpf2Service], null));

    [Theory]
    [InlineData("SBrick", HubType.SBrick)]
    [InlineData("BuWizz2", HubType.BuWizz)]
    [InlineData("PFx Brick 16 MB", HubType.PFx)]
    public void OtherBrands_AreKnownByName(string name, HubType expected) =>
        Assert.Equal(expected, HubIdentifier.Identify(name, [], null));

    [Fact]
    public void OtherDevices_AreIgnored() =>
        Assert.Null(HubIdentifier.Identify("Headphones", [Guid.NewGuid()], [0x01, 0x41]));
}
