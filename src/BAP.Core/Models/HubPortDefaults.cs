using BAP.Core.Enums;

namespace BAP.Core.Models;

/// <summary>
/// The ports each hub type has before anything is known about what is plugged in.
/// </summary>
public static class HubPortDefaults
{
    public static List<PortModel> Create(HubType type) => type switch
    {
        // Firmware before 1.0.00.0224 numbering. The connection renumbers newer hubs.
        HubType.BoostMoveHub => [Port("A", 55), Port("B", 56), Port("C", 1), Port("D", 2)],

        HubType.PoweredUpHub => [Port("A", 0), Port("B", 1), Port("C", 2), Port("D", 3)],

        HubType.PoweredUpRemote =>
            [Port("A", 0, PortFunction.Button), Port("B", 1, PortFunction.Button)],

        HubType.WeDo2SmartHub => [Port("A", 1), Port("B", 2)],

        HubType.SBrick or HubType.BuWizz =>
        [
            Port("A", 0, PortFunction.Motor), Port("B", 2, PortFunction.Motor),
            Port("C", 1, PortFunction.Motor), Port("D", 3, PortFunction.Motor)
        ],

        HubType.PFx =>
        [
            Port("A", 0, PortFunction.Motor), Port("B", 1, PortFunction.Motor),
            Port("C", 2, PortFunction.PfxSpeaker), Port("D", 3, PortFunction.PfxLightController)
        ],

        _ => []
    };

    /// <summary>
    /// Whether the hub reports what is plugged into each port. The others can't tell,
    /// so all their ports count as connected.
    /// </summary>
    public static bool ReportsAttachments(HubType type) => type is
        HubType.PoweredUpHub or HubType.BoostMoveHub or HubType.PoweredUpRemote or HubType.WeDo2SmartHub;

    private static PortModel Port(string id, int value, PortFunction function = PortFunction.NotUsed) =>
        new() { Id = id, Value = value, Function = function };
}
