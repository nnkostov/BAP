using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble.Protocol;

/// <summary>
/// LPF2 protocol implementation for Powered Up Hub and Boost Move Hub.
/// Handles the shared LEGO Wireless Protocol 3.0 used by these hubs.
/// </summary>
public class Lpf2HubConnection : BleHubConnection
{
    // Firmware 1.0.00.0224 renumbered the Boost hub's ports to 0-3
    private const int BoostPortRenumberingVersion = 0x10000224;

    private IBleCharacteristic? _characteristic;

    public Lpf2HubConnection(HubModel hub, IBleAdapter bleAdapter, ILogger<Lpf2HubConnection> logger, MotionGate? gate = null)
        : base(hub, bleAdapter, logger, gate) { }

    protected override int? BrakeSpeed =>
        Hub.Type is HubType.PoweredUpHub or HubType.BoostMoveHub ? 127 : null;

    protected override async Task InitializeAsync(IBleDevice device)
    {
        _characteristic = await RequireCharacteristicAsync(
            device, GattConstants.Lpf2Service, GattConstants.Lpf2Characteristic);

        _characteristic.ValueChanged += OnValueChanged;
        await _characteristic.StartNotificationsAsync();

        // Request firmware version, activate button, battery and voltage reports
        await SendAsync([0x01, 0x03, 0x05]);
        await SendAsync([0x01, 0x02, 0x02]);
        await SendAsync([0x01, 0x06, 0x02]);
        await SendAsync([0x41, 0x3c, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01]);
    }

    protected override Task<bool> SendMotorAsync(PortModel port, int speed, bool urgent) =>
        SendAsync(BuildMotorMessage(Hub.Type, (byte)port.Value, speed, port.Id == "AB"),
            key: MotorKey(port), urgent: urgent, moves: speed != 0 && speed != BrakeSpeed);

    protected override Task SendLightAsync(PortModel port, int brightness)
    {
        port.Speed = brightness;
        return SendAsync([0x81, (byte)port.Value, 0x11, 0x51, 0x00, (byte)brightness], key: MotorKey(port));
    }

    public override async Task SetLedColorAsync(SensorColor color)
    {
        byte ledPort = Hub.Type == HubType.PoweredUpRemote ? (byte)0x34 : (byte)0x32;
        await SendAsync([0x41, ledPort, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]);
        await SendAsync(BuildLedMessage(ledPort, color));
    }

    protected override Task SendGoodbyeAsync(bool powerOff) =>
        SendAsync([0x02, powerOff ? (byte)0x01 : (byte)0x02]);

    protected override void OnClosed()
    {
        if (_characteristic != null)
            _characteristic.ValueChanged -= OnValueChanged;
        _characteristic = null;
    }

    // ── Protocol message builders ──

    internal static byte[] BuildMotorMessage(HubType hubType, byte portValue, int speed, bool isAbPort)
    {
        if (hubType == HubType.BoostMoveHub && isAbPort)
            return [0x81, portValue, 0x11, 0x02, (byte)speed, (byte)speed, 0x64, 0x7f, 0x03];
        if (hubType == HubType.BoostMoveHub)
            return [0x81, portValue, 0x11, 0x01, (byte)speed, 0x64, 0x7f, 0x03];
        if (isAbPort)
            return [0x81, 57, 0x11, 0x02, (byte)speed, (byte)speed];
        return [0x81, portValue, 0x11, 0x51, 0x00, (byte)speed];
    }

    internal static byte[] BuildLedMessage(byte ledPort, SensorColor color) =>
        [0x81, ledPort, 0x11, 0x51, 0x00, (byte)color];

    // ── Message parsing ──

    private void OnValueChanged(object? sender, byte[] data)
    {
        try
        {
            ParseLpf2Stream(data);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error parsing LPF2 message from {HubName}", Hub.Name);
        }
    }

    private void ParseLpf2Stream(byte[] raw)
    {
        int offset = 0;
        while (offset < raw.Length)
        {
            int len = raw[offset];
            if (len < 1 || offset + len > raw.Length) break;

            var message = new byte[len];
            Array.Copy(raw, offset, message, 0, len);
            offset += len;

            if (message.Length < 3) continue;

            switch (message[2])
            {
                case 0x01: ParseDeviceInfo(message); break;
                case 0x04: ParsePortMessage(message); break;
                case 0x45: ParseSensorMessage(message); break;
                case 0x82: break; // port action feedback
            }
        }
    }

    private void ParseDeviceInfo(byte[] data)
    {
        if (data.Length < 6) return;

        if (data[3] == 0x02 && data[5] == 1)
        {
            OnRemoteButtonTriggered(null, RemoteButton.Power);
        }
        else if (data[3] == 0x03 && data.Length >= 9)
        {
            if (Hub.Type == HubType.BoostMoveHub && BitConverter.ToInt32(data, 5) >= BoostPortRenumberingVersion)
                UseCurrentBoostPorts();
        }
        else if (data[3] == 0x06)
        {
            OnBatteryUpdated(data[5], Hub.BatteryVoltage);
        }
    }

    private void ParsePortMessage(byte[] data)
    {
        if (data.Length < 5) return;

        // Only newer Boost firmware has a port 0
        if (Hub.Type == HubType.BoostMoveHub && data[3] == 0)
            UseCurrentBoostPorts();

        var port = GetPortByValue(data[3]);
        if (port == null) return;

        bool connected = data[4] == 1 || data[4] == 2;
        var device = data.Length >= 6 ? (PortDevice)data[5] : PortDevice.Unknown;
        if (connected)
            RegisterDeviceAttachment(port, device);
        OnPortUpdated(port.Id, connected, device);
    }

    private void UseCurrentBoostPorts()
    {
        for (int i = 0; i < Hub.RegisteredPorts.Count && i < 4; i++)
            Hub.RegisteredPorts[i].Value = i;
    }

    private void ParseSensorMessage(byte[] data)
    {
        if (data.Length < 5) return;

        // Voltage reports
        if (data[3] == 0x3b && Hub.Type == HubType.PoweredUpRemote)
        {
            if (data.Length >= 6)
                OnBatteryUpdated(Hub.BatteryLevel, BitConverter.ToUInt16(data, 4) / 500.0);
            return;
        }
        if (data[3] == 0x3c)
        {
            if (data.Length >= 6)
                OnBatteryUpdated(Hub.BatteryLevel, BitConverter.ToUInt16(data, 4) / 400.0);
            return;
        }

        var port = GetPortByValue(data[3]);
        if (port == null || !port.Connected) return;

        switch (port.Device)
        {
            case PortDevice.WeDo2Distance:
            {
                int distance = data[4];
                if (data.Length > 5 && data[5] == 1) distance += 255;

                if (ShouldTriggerDistance(port))
                    OnDistanceTriggered(port.Id, distance);
                break;
            }
            case PortDevice.BoostDistance:
            {
                if (data.Length < 8) break;

                double distance = data[5] * 1.5;
                double partial = data[7];
                if (partial > 0) distance += 1.0 / partial;

                if (ShouldTriggerDistance(port))
                    OnDistanceTriggered(port.Id, (int)distance);

                if (partial > 5)
                {
                    var color = (SensorColor)data[4];
                    if (ShouldTriggerColor(port))
                        OnColorTriggered(port.Id, color);
                }
                break;
            }
            case PortDevice.PoweredUpRemoteButton:
            {
                var button = data[4] switch
                {
                    0x01 => RemoteButton.Plus,
                    0xff => RemoteButton.Minus,
                    0x7f => RemoteButton.Stop,
                    0x00 => RemoteButton.Released,
                    _ => (RemoteButton?)null
                };
                if (button.HasValue)
                    OnRemoteButtonTriggered(port.Id, button.Value);
                break;
            }
        }
    }

    private void RegisterDeviceAttachment(PortModel port, PortDevice device)
    {
        AssignFunction(port, device);
        if (device == PortDevice.PoweredUpRemoteButton)
            port.Function = PortFunction.Button;
        if (device == PortDevice.LedLights)
            _ = SendLightAsync(port, 100);

        // Activate sensor reports for distance/color sensors
        if (device == PortDevice.BoostDistance || device == PortDevice.WeDo2Distance || device == PortDevice.PoweredUpRemoteButton)
        {
            byte sensorType = device == PortDevice.BoostDistance ? (byte)0x08 : (byte)0x00;
            _ = ActivatePortDeviceAsync((byte)port.Value, sensorType);
        }
    }

    private async Task ActivatePortDeviceAsync(byte portValue, byte type)
    {
        await WriteAsync(_characteristic, [0x01, 0x00]);
        await SendAsync([0x41, portValue, type, 0x01, 0x00, 0x00, 0x00, 0x01]);
    }

    private static bool ShouldTriggerDistance(PortModel port) =>
        Environment.TickCount64 - port.LastDistanceTick > port.DistanceColorCooldownMs;

    private static bool ShouldTriggerColor(PortModel port) =>
        Environment.TickCount64 - port.LastColorTick > port.DistanceColorCooldownMs;

    /// <summary>
    /// Queue a message with the length and hub ID header that LPF2 expects.
    /// </summary>
    private Task<bool> SendAsync(byte[] message, string? key = null, bool urgent = false, bool moves = false) =>
        WriteAsync(_characteristic, [(byte)(message.Length + 2), 0x00, .. message], key: key, urgent: urgent, moves: moves);
}
