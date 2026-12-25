using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble.Protocol;

/// <summary>
/// SBrick protocol implementation. SBrick uses its own BLE protocol with
/// a dedicated commands characteristic and periodic ADC sensor polling.
/// </summary>
public class SBrickHubConnection : BleHubConnection
{
    private IBleCharacteristic? _characteristic;
    private IBleCharacteristic? _commandCharacteristic;
    private Timer? _pingTimer;
    private int _maxCurrent;

    public SBrickHubConnection(HubModel hub, IBleAdapter bleAdapter, ILogger<SBrickHubConnection> logger, MotionGate? gate = null)
        : base(hub, bleAdapter, logger, gate) { }

    protected override async Task InitializeAsync(IBleDevice device)
    {
        _characteristic = await RequireCharacteristicAsync(
            device, GattConstants.SBrickService, GattConstants.SBrickCharacteristic);
        _commandCharacteristic = await RequireCharacteristicAsync(
            device, GattConstants.SBrickService, GattConstants.SBrickCommands);

        _characteristic.ValueChanged += OnValueChanged;
        await _characteristic.StartNotificationsAsync();

        // Enable ADC channels for sensor + voltage monitoring
        await WriteAsync(_commandCharacteristic, [0x2C, 0x01, 0x03, 0x05, 0x07, 0x08]);
        await WriteAsync(_commandCharacteristic, [0x2E, 0x01, 0x03, 0x05, 0x07, 0x08]);

        // Start keepalive ping timer (150ms interval)
        _pingTimer = new Timer(_ => _ = WriteAsync(_commandCharacteristic, [0x02], key: "ping"), null, 150, 150);
    }

    protected override Task<bool> SendMotorAsync(PortModel port, int speed, bool urgent) =>
        WriteAsync(_commandCharacteristic, BuildMotorCommand((byte)port.Value, speed),
            key: MotorKey(port), urgent: urgent, moves: speed != 0);

    protected override Task SendLightAsync(PortModel port, int brightness)
    {
        port.Speed = brightness;
        return WriteAsync(_commandCharacteristic, [0x01, (byte)port.Value, 1, (byte)(brightness * 2.5)], key: MotorKey(port));
    }

    // SBrick has no built-in LED to control
    public override Task SetLedColorAsync(SensorColor color) => Task.CompletedTask;

    protected override void OnClosed()
    {
        _pingTimer?.Dispose();
        _pingTimer = null;
        if (_characteristic != null)
            _characteristic.ValueChanged -= OnValueChanged;
        _characteristic = null;
        _commandCharacteristic = null;
    }

    /// <summary>
    /// Builds the SBrick motor command: [0x01, channel, direction, power].
    /// </summary>
    internal static byte[] BuildMotorCommand(byte channel, int speed) =>
        [0x01, channel, (byte)(speed > 0 ? 0 : 1), (byte)Math.Abs(speed * 2.5)];

    private void OnValueChanged(object? sender, byte[] raw)
    {
        try
        {
            ParseSBrickStream(raw);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error parsing SBrick message from {HubName}", Hub.Name);
        }
    }

    private void ParseSBrickStream(byte[] raw)
    {
        int offset = 0;
        while (offset < raw.Length)
        {
            if (offset >= raw.Length) break;
            byte len = raw[offset];
            if (len < 1 || offset + 1 + len > raw.Length) break;

            var message = new byte[len];
            Array.Copy(raw, offset + 1, message, 0, len);
            offset += 1 + len;

            if (message.Length < 2) continue;

            switch (message[0])
            {
                case 0x04: ParseStatus(message); break;
                case 0x06: ParseAdcData(message); break;
            }
        }
    }

    private void ParseStatus(byte[] message)
    {
        switch (message[1])
        {
            case 0x00: break; // ACK
            case 0x08: Logger.LogWarning("SBrick {HubName}: thermal protection active", Hub.Name); break;
            default: Logger.LogDebug("SBrick status: {Code}", message[1]); break;
        }
    }

    private void ParseAdcData(byte[] message)
    {
        int portId = 0;
        for (int i = 0; i < message.Length - 1; i += 2)
        {
            if (i + 2 >= message.Length) break;
            var val = (short)(((message[i + 1] & 0xF0) >> 4) | (message[i + 2] << 4));
            int channel = message[i + 1] & 0x0F;

            if (channel == 8)
            {
                double battery = val / 4092f * 100f * 2.6f;
                _maxCurrent = (int)(val / 2.85f);
                OnBatteryUpdated((int)battery);
            }
            else
            {
                int mappedPortId = channel switch
                {
                    1 => 0, 3 => 2, 5 => 1, _ => 3
                };

                if (mappedPortId < Hub.RegisteredPorts.Count)
                {
                    var port = Hub.RegisteredPorts[mappedPortId];
                    if (port.Function == PortFunction.Sensor && ShouldTriggerDistance(port))
                    {
                        // Sensor readings scale with the battery voltage, so calibrate against it
                        port.MaxDistance = _maxCurrent;
                        port.MinDistance = port.MinDistance == 0 ? _maxCurrent - 50 : Math.Min(val, port.MinDistance);

                        float distRatio = port.MaxDistance != port.MinDistance
                            ? (float)(val - port.MinDistance) / (port.MaxDistance - port.MinDistance)
                            : 0;
                        int distance = (int)(distRatio * 10f);
                        OnDistanceTriggered(port.Id, distance);
                    }
                }
                portId++;
            }
        }
    }

    private static bool ShouldTriggerDistance(PortModel port) =>
        Environment.TickCount64 - port.LastDistanceTick > port.DistanceColorCooldownMs;
}
