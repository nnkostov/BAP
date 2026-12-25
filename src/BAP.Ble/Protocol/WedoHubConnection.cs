using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble.Protocol;

/// <summary>
/// WeDo 2.0 Smart Hub protocol implementation. Uses multiple GATT characteristics
/// for port detection, sensor data, motor control, and battery monitoring.
/// </summary>
public class WedoHubConnection : BleHubConnection
{
    private IBleCharacteristic? _motorCharacteristic;
    private IBleCharacteristic? _portTypeCharacteristic;
    private IBleCharacteristic? _sensorCharacteristic;
    private IBleCharacteristic? _buttonCharacteristic;
    private IBleCharacteristic? _batteryCharacteristic;
    private IBleCharacteristic? _portTypeWriteCharacteristic;
    private IBleCharacteristic? _disconnectCharacteristic;

    public WedoHubConnection(HubModel hub, IBleAdapter bleAdapter, ILogger<WedoHubConnection> logger, MotionGate? gate = null)
        : base(hub, bleAdapter, logger, gate) { }

    protected override async Task InitializeAsync(IBleDevice device)
    {
        // Main service characteristics
        _portTypeCharacteristic = await device.GetCharacteristicAsync(GattConstants.WedoService, GattConstants.WedoPortType);
        _buttonCharacteristic = await device.GetCharacteristicAsync(GattConstants.WedoService, GattConstants.WedoButton);
        _disconnectCharacteristic = await device.GetCharacteristicAsync(GattConstants.WedoService, GattConstants.WedoDisconnect);

        // Sensor service characteristics
        _sensorCharacteristic = await device.GetCharacteristicAsync(GattConstants.WedoSensorService, GattConstants.WedoSensorValue);
        _portTypeWriteCharacteristic = await device.GetCharacteristicAsync(GattConstants.WedoSensorService, GattConstants.WedoPortTypeWrite);
        _motorCharacteristic = await RequireCharacteristicAsync(device, GattConstants.WedoSensorService, GattConstants.WedoMotorWrite);

        // Battery service
        _batteryCharacteristic = await device.GetCharacteristicAsync(GattConstants.WedoBatteryService, GattConstants.WedoBattery);

        // Subscribe to notifications
        if (_portTypeCharacteristic != null)
        {
            _portTypeCharacteristic.ValueChanged += OnPortTypeChanged;
            await _portTypeCharacteristic.StartNotificationsAsync();
        }
        if (_sensorCharacteristic != null)
        {
            _sensorCharacteristic.ValueChanged += OnSensorValueChanged;
            await _sensorCharacteristic.StartNotificationsAsync();
        }
        if (_buttonCharacteristic != null)
        {
            _buttonCharacteristic.ValueChanged += OnButtonChanged;
            await _buttonCharacteristic.StartNotificationsAsync();
        }
        if (_batteryCharacteristic != null)
        {
            _batteryCharacteristic.ValueChanged += OnBatteryChanged;
            await _batteryCharacteristic.StartNotificationsAsync();
        }
    }

    protected override Task<bool> SendMotorAsync(PortModel port, int speed, bool urgent) =>
        WriteAsync(_motorCharacteristic, [(byte)port.Value, 0x01, 0x02, (byte)speed],
            key: MotorKey(port), urgent: urgent, moves: speed != 0);

    protected override Task SendLightAsync(PortModel port, int brightness)
    {
        port.Speed = brightness;
        return WriteAsync(_motorCharacteristic, [(byte)port.Value, 0x01, 0x02, (byte)brightness], key: MotorKey(port));
    }

    public override async Task SetLedColorAsync(SensorColor color)
    {
        // Activate LED port, then set color
        await WriteAsync(_portTypeWriteCharacteristic, [0x06, 0x17, 0x01, 0x01]);
        await WriteAsync(_motorCharacteristic, [0x06, 0x04, 0x01, (byte)color]);
    }

    protected override Task SendGoodbyeAsync(bool powerOff) =>
        WriteAsync(_disconnectCharacteristic, Array.Empty<byte>());

    protected override void OnClosed()
    {
        if (_portTypeCharacteristic != null) _portTypeCharacteristic.ValueChanged -= OnPortTypeChanged;
        if (_sensorCharacteristic != null) _sensorCharacteristic.ValueChanged -= OnSensorValueChanged;
        if (_buttonCharacteristic != null) _buttonCharacteristic.ValueChanged -= OnButtonChanged;
        if (_batteryCharacteristic != null) _batteryCharacteristic.ValueChanged -= OnBatteryChanged;
        _motorCharacteristic = null;
    }

    private void OnPortTypeChanged(object? sender, byte[] data)
    {
        if (data.Length < 2) return;

        var port = GetPortByValue(data[0]);
        if (port == null) return;

        bool connected = data[1] == 1;
        var device = data.Length > 3 ? (PortDevice)data[3] : PortDevice.Unknown;
        if (connected)
        {
            AssignFunction(port, device);
            if (device is PortDevice.BoostDistance or PortDevice.WeDo2Distance)
                _ = ActivatePortDeviceAsync((byte)port.Value, 0x00);
        }
        OnPortUpdated(port.Id, connected, device);
    }

    private void OnSensorValueChanged(object? sender, byte[] data)
    {
        try
        {
            if (data.Length < 2) return;

            if (data[0] == 0x01)
            {
                OnRemoteButtonTriggered(null, RemoteButton.Power);
                return;
            }

            var port = GetPortByValue(data[1]);
            if (port == null || !port.Connected) return;

            switch (port.Device)
            {
                case PortDevice.WeDo2Distance:
                {
                    int distance = data[2];
                    if (data.Length > 3 && data[3] == 1) distance += 255;

                    if (ShouldTriggerDistance(port))
                        OnDistanceTriggered(port.Id, distance);
                    break;
                }
                case PortDevice.BoostDistance:
                {
                    int distance = data[2];
                    if (ShouldTriggerDistance(port))
                        OnDistanceTriggered(port.Id, distance);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Error parsing WeDo sensor data from {HubName}", Hub.Name);
        }
    }

    private void OnButtonChanged(object? sender, byte[] data)
    {
        // WeDo 2.0 button press notification
    }

    private void OnBatteryChanged(object? sender, byte[] data)
    {
        if (data.Length > 0)
            OnBatteryUpdated(data[0]);
    }

    private async Task ActivatePortDeviceAsync(byte portValue, byte type)
    {
        await WriteAsync(_portTypeWriteCharacteristic,
            [0x01, 0x02, portValue, type, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x01]);
    }

    private static bool ShouldTriggerDistance(PortModel port) =>
        Environment.TickCount64 - port.LastDistanceTick > port.DistanceColorCooldownMs;
}
