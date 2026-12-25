using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using BAP.Ble.Protocol;
using Microsoft.Extensions.Logging;

namespace BAP.Ble;

/// <summary>
/// Creates the appropriate IHubConnection based on the hub's type.
/// </summary>
public class HubConnectionFactory : IHubConnectionFactory
{
    private readonly IBleAdapter _bleAdapter;
    private readonly ILoggerFactory _loggerFactory;
    private readonly MotionGate _gate;

    public HubConnectionFactory(IBleAdapter bleAdapter, ILoggerFactory loggerFactory, MotionGate? gate = null)
    {
        _bleAdapter = bleAdapter;
        _loggerFactory = loggerFactory;
        _gate = gate ?? new MotionGate();
    }

    public IHubConnection Create(HubModel hub) => hub.Type switch
    {
        HubType.PoweredUpHub or HubType.BoostMoveHub or HubType.PoweredUpRemote =>
            new Lpf2HubConnection(hub, _bleAdapter, _loggerFactory.CreateLogger<Lpf2HubConnection>(), _gate),

        HubType.SBrick =>
            new SBrickHubConnection(hub, _bleAdapter, _loggerFactory.CreateLogger<SBrickHubConnection>(), _gate),

        HubType.WeDo2SmartHub =>
            new WedoHubConnection(hub, _bleAdapter, _loggerFactory.CreateLogger<WedoHubConnection>(), _gate),

        HubType.BuWizz =>
            new BuWizzHubConnection(hub, _bleAdapter, _loggerFactory.CreateLogger<BuWizzHubConnection>(), _gate),

        HubType.PFx =>
            new PFxHubConnection(hub, _bleAdapter, _loggerFactory.CreateLogger<PFxHubConnection>(), _gate),

        HubType.EV3 => throw new NotSupportedException(
            "EV3 uses serial/Bluetooth SPP, not BLE. Use a serial-based IHubConnection implementation."),

        _ => throw new ArgumentOutOfRangeException(nameof(hub), hub.Type, "Unsupported hub type")
    };
}
