using BAP.Ble.Protocol;
using BAP.Core.Enums;

namespace BAP.Ble;

/// <summary>
/// Works out which supported hub, if any, sent a Bluetooth advertisement.
/// </summary>
internal static class HubIdentifier
{
    public static HubType? Identify(string name, IReadOnlyCollection<Guid> services, byte[]? manufacturerData)
    {
        if (services.Contains(GattConstants.Lpf2Service))
        {
            // The hub's model is the second byte. Without it we can't tell a Boost hub from a train hub.
            if (manufacturerData is not { Length: >= 2 }) return null;
            return manufacturerData[1] switch
            {
                0x40 => HubType.BoostMoveHub,
                0x42 => HubType.PoweredUpRemote,
                _ => HubType.PoweredUpHub
            };
        }
        if (services.Contains(GattConstants.WedoService)) return HubType.WeDo2SmartHub;
        if (services.Contains(GattConstants.SBrickService) || name.Contains("SBrick")) return HubType.SBrick;
        if (services.Contains(GattConstants.BuWizzService) || name.Contains("Wizz")) return HubType.BuWizz;
        if (services.Contains(GattConstants.PFxService) || name.Contains("PFx")) return HubType.PFx;
        return null;
    }
}
