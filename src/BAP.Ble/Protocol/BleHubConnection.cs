using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble.Protocol;

/// <summary>
/// Base class for BLE hub connections. Provides shared wiring for
/// IBleAdapter/IBleDevice usage and event dispatch. Subclasses implement
/// protocol-specific message building and parsing.
/// </summary>
public abstract class BleHubConnection : IHubConnection
{
    private static readonly TimeSpan BrakeHoldTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DisconnectDrainTime = TimeSpan.FromSeconds(1);

    protected readonly IBleAdapter BleAdapter;
    protected readonly ILogger Logger;
    protected IBleDevice? Device;

    private readonly MotionGate _gate;
    private readonly object _motorLock = new();
    private readonly Dictionary<string, int> _motorVersions = [];
    private HubCommandQueue? _queue;
    private volatile bool _closingOnPurpose;

    public HubModel Hub { get; }
    public bool IsConnected => Hub.IsConnected;

    public event EventHandler<HubColorEventArgs>? ColorTriggered;
    public event EventHandler<HubDistanceEventArgs>? DistanceTriggered;
    public event EventHandler<HubRemoteButtonEventArgs>? RemoteButtonTriggered;
    public event EventHandler<HubBatteryEventArgs>? BatteryUpdated;
    public event EventHandler<HubPortEventArgs>? PortUpdated;
    public event EventHandler? Disconnected;

    protected BleHubConnection(HubModel hub, IBleAdapter bleAdapter, ILogger logger, MotionGate? gate)
    {
        Hub = hub;
        BleAdapter = bleAdapter;
        Logger = logger;
        _gate = gate ?? new MotionGate();
    }

    // ── Protocol specifics ──

    /// <summary>
    /// Find the hub's characteristics, subscribe to them and send any start-up messages.
    /// </summary>
    protected abstract Task InitializeAsync(IBleDevice device);

    /// <summary>
    /// Queue the hub's motor command. Must queue it before returning the task,
    /// because callers rely on the call order being the send order.
    /// </summary>
    protected abstract Task<bool> SendMotorAsync(PortModel port, int speed, bool urgent);

    protected abstract Task SendLightAsync(PortModel port, int brightness);
    public abstract Task SetLedColorAsync(SensorColor color);

    /// <summary>
    /// The speed value that brakes instead of coasting, on hubs that have one.
    /// </summary>
    protected virtual int? BrakeSpeed => null;

    /// <summary>
    /// Say goodbye to the hub before the link is closed.
    /// </summary>
    protected virtual Task SendGoodbyeAsync(bool powerOff) => Task.CompletedTask;

    /// <summary>
    /// Stop timers and forget characteristics. Called on every kind of disconnect.
    /// </summary>
    protected virtual void OnClosed() { }

    // ── Connecting ──

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (Hub.RegisteredPorts.Count == 0)
            Hub.RegisteredPorts.AddRange(HubPortDefaults.Create(Hub.Type));
        foreach (var port in Hub.RegisteredPorts)
        {
            port.Speed = 0;
            port.Connected = !HubPortDefaults.ReportsAttachments(Hub.Type);
        }

        var device = await BleAdapter.ConnectAsync(Hub.BluetoothAddress, cancellationToken)
            ?? throw new InvalidOperationException($"Failed to connect to {Hub.Name}");
        _closingOnPurpose = false;
        Device = device;
        _queue = new HubCommandQueue(_gate, ex => HandleLost(device, ex));
        device.Disconnected += OnDeviceDisconnected;

        try
        {
            await InitializeAsync(device).WaitAsync(cancellationToken);

            // A hub that dropped out may still be running at its old speed.
            if (!await StopAllMotorsAsync() || Device != device)
                throw new InvalidOperationException($"{Hub.Name} disconnected while starting up");
            await SetLedColorAsync(Hub.LedColor == SensorColor.Black ? SensorColor.Green : Hub.LedColor);
        }
        catch
        {
            Close(device);
            throw;
        }

        Hub.IsConnected = true;
        if (Device != device)
        {
            Hub.IsConnected = false;
            throw new InvalidOperationException($"{Hub.Name} disconnected while starting up");
        }
        Logger.LogInformation("{HubName} ({HubType}) connected", Hub.Name, Hub.Type);
    }

    public async Task DisconnectAsync(bool powerOff = false)
    {
        if (Device is not { } device) return;

        _closingOnPurpose = true;
        await StopAllMotorsAsync();
        await SendGoodbyeAsync(powerOff);
        if (_queue is { } queue)
            await queue.DrainAsync(DisconnectDrainTime);

        if (Close(device))
            await device.DisconnectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        GC.SuppressFinalize(this);
    }

    private void OnDeviceDisconnected(object? sender, EventArgs e)
    {
        if (sender is IBleDevice device)
            HandleLost(device, null);
    }

    private void HandleLost(IBleDevice device, Exception? reason)
    {
        bool wasConnected = Hub.IsConnected;
        if (!Close(device)) return;

        Logger.LogWarning(reason, "{HubName} lost Bluetooth connection", Hub.Name);
        if (wasConnected && !_closingOnPurpose)
            Disconnected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Tear down the link once. Returns false if it was already closed.
    /// </summary>
    private bool Close(IBleDevice device)
    {
        if (Interlocked.CompareExchange(ref Device, null, device) != device) return false;

        device.Disconnected -= OnDeviceDisconnected;
        _queue?.Close();
        OnClosed();
        lock (_motorLock)
        {
            foreach (var port in Hub.RegisteredPorts)
            {
                port.Speed = 0;
                NextVersion(port.Id);
            }
        }
        Hub.IsBusy = false;
        Hub.IsConnected = false;
        device.Dispose();
        return true;
    }

    // ── Motors and lights ──

    public Task SetMotorSpeedAsync(string port, int speed)
    {
        speed = Math.Clamp(speed, -100, 100);
        if (GetPort(port) is not { } portObj) return Task.CompletedTask;
        if (speed == 0) return StopMotorAsync(port);

        lock (_motorLock)
        {
            if (_gate.IsClosed || Device == null) return Task.CompletedTask;
            NextVersion(port);
            SetSpeed(portObj, speed);
            return SendMotorAsync(portObj, speed, urgent: false);
        }
    }

    public Task StopMotorAsync(string port, bool brake = false)
    {
        if (GetPort(port) is not { } portObj) return Task.CompletedTask;
        lock (_motorLock)
            return SendStop(portObj, brake);
    }

    public async Task<bool> StopAllMotorsAsync()
    {
        List<Task> stops = [];
        HubCommandQueue? queue;
        lock (_motorLock)
        {
            queue = _queue;
            if (Device == null || queue == null) return false;

            var motors = Hub.RegisteredPorts.Where(CanMove).ToList();
            foreach (var port in motors)
                port.Speed = 0;
            foreach (var port in motors)
                stops.Add(SendStop(port, brake: true));
        }
        await Task.WhenAll(stops);
        return Device != null;
    }

    public async Task ActivateSwitchAsync(string port, bool left)
    {
        if (GetPort(port) is not { } portObj) return;

        (int power, int pulseMs, int pulses) = portObj.Function switch
        {
            PortFunction.SwitchDoublecross => (100, 700, 2),
            PortFunction.SwitchTrixBrix => (40, 500, 1),
            _ => (100, 500, 1)
        };
        portObj.TargetSpeed = left ? -power : power;
        int speed = portObj.TargetSpeed;

        for (int i = 0; i < pulses; i++)
        {
            if (i > 0) await Task.Delay(200);

            int version;
            lock (_motorLock)
            {
                if (_gate.IsClosed || Device == null) return;
                version = NextVersion(port);
                SetSpeed(portObj, speed);
                _ = SendMotorAsync(portObj, speed, urgent: false);
            }
            await Task.Delay(pulseMs);
            lock (_motorLock)
            {
                // Something newer took over this port, so it's no longer ours to stop.
                if (_motorVersions[port] != version) return;
                _ = SendStop(portObj, brake: portObj.Function == PortFunction.SwitchStandard);
            }
        }
    }

    public Task SetLightBrightnessAsync(string port, int brightness) =>
        GetPort(port) is { } portObj && Device != null
            ? SendLightAsync(portObj, Math.Clamp(brightness, 0, 100))
            : Task.CompletedTask;

    private static bool CanMove(PortModel port) =>
        port.Speed != 0 && !IsLight(port) ||
        port.Function is PortFunction.Motor or PortFunction.TrainMotor or PortFunction.SwitchStandard
            or PortFunction.SwitchDoublecross or PortFunction.SwitchTrixBrix;

    protected static bool IsLight(PortModel port) =>
        port.Function is PortFunction.Light or PortFunction.PfxLightController;

    /// <summary>Call with the motor lock held.</summary>
    private Task SendStop(PortModel port, bool brake)
    {
        int version = NextVersion(port.Id);
        SetSpeed(port, 0);

        bool holds = brake && BrakeSpeed != null;
        var sent = SendMotorAsync(port, holds ? BrakeSpeed!.Value : 0, urgent: true);
        if (holds)
            _ = ReleaseBrakeAsync(port, version);
        return sent;
    }

    private async Task ReleaseBrakeAsync(PortModel port, int version)
    {
        await Task.Delay(BrakeHoldTime);
        lock (_motorLock)
        {
            // Skip it if the motor was given anything else to do in the meantime.
            if (_motorVersions[port.Id] == version)
                _ = SendMotorAsync(port, 0, urgent: true);
        }
    }

    private int NextVersion(string port) =>
        _motorVersions[port] = _motorVersions.GetValueOrDefault(port) + 1;

    private void SetSpeed(PortModel port, int speed)
    {
        port.Speed = speed;
        Hub.IsBusy = Hub.RegisteredPorts.Any(p => p.Speed != 0 && !IsLight(p));
    }

    // ── Event helpers for subclasses ──

    protected void OnColorTriggered(string portId, SensorColor color)
    {
        var port = Hub.RegisteredPorts.FirstOrDefault(p => p.Id == portId);
        if (port != null)
        {
            port.LatestColor = color;
            port.LastColorTick = Environment.TickCount64;
        }
        ColorTriggered?.Invoke(this, new HubColorEventArgs { PortId = portId, Color = color });
    }

    protected void OnDistanceTriggered(string portId, int distance)
    {
        var port = Hub.RegisteredPorts.FirstOrDefault(p => p.Id == portId);
        if (port != null)
        {
            port.LatestDistance = distance;
            port.LastDistanceTick = Environment.TickCount64;
        }
        DistanceTriggered?.Invoke(this, new HubDistanceEventArgs { PortId = portId, Distance = distance });
    }

    protected void OnRemoteButtonTriggered(string? portId, RemoteButton button)
    {
        RemoteButtonTriggered?.Invoke(this, new HubRemoteButtonEventArgs { PortId = portId, Button = button });
    }

    protected void OnBatteryUpdated(double level, double voltage = 0)
    {
        Hub.BatteryLevel = level;
        Hub.BatteryVoltage = voltage;
        BatteryUpdated?.Invoke(this, new HubBatteryEventArgs { BatteryLevel = level, BatteryVoltage = voltage });
    }

    protected void OnPortUpdated(string portId, bool connected, PortDevice device)
    {
        var port = Hub.RegisteredPorts.FirstOrDefault(p => p.Id == portId);
        if (port != null)
        {
            port.Connected = connected;
            port.Device = device;
        }
        PortUpdated?.Invoke(this, new HubPortEventArgs { PortId = portId, Connected = connected, Device = device });
    }

    /// <summary>
    /// Give a newly plugged-in device its obvious role, unless the user already chose one.
    /// </summary>
    protected void AssignFunction(PortModel port, PortDevice device)
    {
        bool isMotor = device is PortDevice.BasicMotor or PortDevice.TrainMotor or PortDevice.BoostMotor
            or PortDevice.BoostExtMotor or PortDevice.EV3Motor
            or PortDevice.ControlPlusLMotor or PortDevice.ControlPlusXlMotor;

        if (port.Function == PortFunction.NotUsed)
        {
            port.Function = device switch
            {
                PortDevice.TrainMotor => PortFunction.TrainMotor,
                PortDevice.BoostDistance or PortDevice.WeDo2Distance => PortFunction.Sensor,
                PortDevice.LedLights => PortFunction.Light,
                _ => isMotor ? PortFunction.Motor : PortFunction.NotUsed
            };
        }
        if (port.Function == PortFunction.TrainMotor)
            Hub.TrainMotorPort ??= port.Id;

        // Nothing should start moving just because it was plugged in
        if (isMotor)
            _ = StopMotorAsync(port.Id);
    }

    protected PortModel? GetPort(string portId) =>
        Hub.RegisteredPorts.FirstOrDefault(p => p.Id == portId);

    protected PortModel? GetPortByValue(int value) =>
        Hub.RegisteredPorts.FirstOrDefault(p => p.Value == value);

    protected static string MotorKey(PortModel port) => $"motor:{port.Id}";

    /// <summary>
    /// Queue a write. See <see cref="HubCommandQueue.EnqueueAsync"/>.
    /// </summary>
    protected Task<bool> WriteAsync(
        IBleCharacteristic? characteristic, byte[] data, bool withResponse = false,
        string? key = null, bool urgent = false, bool moves = false) =>
        WriteAsync(characteristic, [data], withResponse, key, urgent, moves);

    protected Task<bool> WriteAsync(
        IBleCharacteristic? characteristic, IReadOnlyList<byte[]> packets, bool withResponse = false,
        string? key = null, bool urgent = false, bool moves = false)
    {
        if (characteristic == null || _queue is not { } queue) return Task.FromResult(false);
        return queue.EnqueueAsync(characteristic, packets, withResponse, key, urgent, moves);
    }

    protected async Task<IBleCharacteristic> RequireCharacteristicAsync(IBleDevice device, Guid service, Guid characteristic) =>
        await device.GetCharacteristicAsync(service, characteristic)
        ?? throw new InvalidOperationException($"{Hub.Name} did not offer the expected {Hub.Type} controls");
}
