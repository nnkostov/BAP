using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble.Protocol;

/// <summary>
/// BuWizz hub protocol implementation. Simple 4-channel motor controller
/// with a single command characteristic. All motor speeds are sent as a
/// 6-byte packet: [0x10, chA, chB, chC, chD, 0x00].
/// </summary>
public class BuWizzHubConnection : BleHubConnection
{
    private IBleCharacteristic? _characteristic;

    public BuWizzHubConnection(HubModel hub, IBleAdapter bleAdapter, ILogger<BuWizzHubConnection> logger, MotionGate? gate = null)
        : base(hub, bleAdapter, logger, gate) { }

    protected override async Task InitializeAsync(IBleDevice device)
    {
        _characteristic = await RequireCharacteristicAsync(
            device, GattConstants.BuWizzService, GattConstants.BuWizzCharacteristic);

        // Set power level to max (4)
        await WriteAsync(_characteristic, [0x11, 4], withResponse: true);
    }

    protected override Task<bool> SendMotorAsync(PortModel port, int speed, bool urgent) =>
        SendAllPortsAsync(urgent);

    protected override Task SendLightAsync(PortModel port, int brightness)
    {
        port.Speed = brightness;
        return SendAllPortsAsync(urgent: false);
    }

    // BuWizz has no addressable LED
    public override Task SetLedColorAsync(SensorColor color) => Task.CompletedTask;

    protected override void OnClosed() => _characteristic = null;

    /// <summary>
    /// Builds the BuWizz motor packet: [0x10, portA, portB, portC, portD, 0x00].
    /// </summary>
    internal byte[] BuildMotorPacket()
    {
        var data = new byte[6];
        data[0] = 0x10;
        for (int i = 0; i < Hub.RegisteredPorts.Count && i < 4; i++)
            data[i + 1] = (byte)Hub.RegisteredPorts[i].Speed;
        data[5] = 0;
        return data;
    }

    // One packet carries every port, so a newer packet always replaces a waiting one.
    private Task<bool> SendAllPortsAsync(bool urgent) =>
        WriteAsync(_characteristic, BuildMotorPacket(), withResponse: true, key: "motors", urgent: urgent,
            moves: Hub.RegisteredPorts.Any(p => p.Speed != 0 && !IsLight(p)));
}
