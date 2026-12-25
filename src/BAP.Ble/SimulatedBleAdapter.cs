using BAP.Ble.Protocol;
using BAP.Core.Enums;
using BAP.Core.Interfaces;

namespace BAP.Ble;

/// <summary>
/// Pretends that a few hubs are switched on nearby. Used by the tests, and by the app's
/// --simulated-hubs option for trying it without any hardware.
/// </summary>
public sealed class SimulatedBleAdapter(IEnumerable<SimulatedHub> hubs) : IBleAdapter
{
    private readonly List<SimulatedHub> _hubs = [.. hubs];
    private CancellationTokenSource? _scan;

    public bool IsScanning => _scan != null;
    public event EventHandler<BleDeviceDiscoveredEventArgs>? DeviceDiscovered;
    public event EventHandler<string>? ScanFailed;

    public Task StartScanningAsync(CancellationToken cancellationToken = default)
    {
        _scan = new CancellationTokenSource();
        _ = AdvertiseAsync(_scan.Token);
        return Task.CompletedTask;
    }

    public Task StopScanningAsync()
    {
        _scan?.Cancel();
        _scan = null;
        return Task.CompletedTask;
    }

    public void FailScan(string reason)
    {
        StopScanningAsync();
        ScanFailed?.Invoke(this, reason);
    }

    public Task<IBleDevice?> ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default) =>
        Task.FromResult<IBleDevice?>(_hubs.FirstOrDefault(h => h.Address == bluetoothAddress && h.IsInRange)?.Connect());

    private async Task AdvertiseAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            foreach (var hub in _hubs.Where(h => h is { IsInRange: true, IsLinked: false }))
            {
                // Real hubs split this over two packets as well
                DeviceDiscovered?.Invoke(this, new BleDeviceDiscoveredEventArgs
                {
                    BluetoothAddress = hub.Address, Name = "", ServiceUuids = [GattConstants.Lpf2Service],
                    ManufacturerData = [0x00, hub.SystemType]
                });
                DeviceDiscovered?.Invoke(this, new BleDeviceDiscoveredEventArgs
                {
                    BluetoothAddress = hub.Address, Name = hub.Name
                });
            }
            await Task.Delay(50, CancellationToken.None);
        }
    }
}

/// <summary>
/// A pretend LEGO Powered Up (LPF2) hub that records what it is told.
/// </summary>
public sealed class SimulatedHub(ulong address, string name, params (byte Port, PortDevice Device)[] attached)
{
    private readonly object _lock = new();
    private readonly List<byte[]> _received = [];
    private Link? _link;

    public ulong Address => address;
    public string Name => name;
    public byte SystemType { get; init; } = 0x41;
    public bool IsInRange { get; private set; } = true;
    public bool IsLinked { get { lock (_lock) return _link != null; } }

    /// <summary>How long each write takes.</summary>
    public TimeSpan WriteTime { get; set; } = TimeSpan.Zero;

    /// <summary>The number of coming writes that should fail.</summary>
    public int WritesToFail { get; set; }

    /// <summary>Every message received, oldest first.</summary>
    public IReadOnlyList<byte[]> Received { get { lock (_lock) return [.. _received]; } }

    /// <summary>The motor values one port was sent, oldest first. 127 is the brake.</summary>
    public IReadOnlyList<int> MotorValues(byte port) =>
        [.. Received.Where(m => m.Length == 8 && m[2] == 0x81 && m[3] == port && m[5] == 0x51).Select(m => (int)(sbyte)m[7])];

    public void ForgetReceived() { lock (_lock) _received.Clear(); }

    /// <summary>Two trains with a color sensor each, and a hub that drives a track switch.</summary>
    public static IReadOnlyList<SimulatedHub> DemoSet() =>
    [
        new(0xA10000000001, "Horizon Express", (0, PortDevice.TrainMotor), (1, PortDevice.BoostDistance)),
        new(0xA10000000002, "Emerald Night", (0, PortDevice.TrainMotor), (1, PortDevice.LedLights)),
        new(0xA10000000003, "Yard switches", (0, PortDevice.BasicMotor))
    ];

    public void GoOutOfRange()
    {
        IsInRange = false;
        Drop();
    }

    public void ComeBack() => IsInRange = true;

    /// <summary>Report a color seen up close by the sensor on a port.</summary>
    public void SeeColor(byte port, SensorColor color) =>
        Notify([0x08, 0x00, 0x45, port, (byte)color, 0x01, 0x00, 0x0A]);

    internal IBleDevice Connect()
    {
        lock (_lock)
            return _link = new Link(this);
    }

    private void Drop()
    {
        Link? link;
        lock (_lock)
        {
            link = _link;
            _link = null;
        }
        link?.RaiseDisconnected();
    }

    private void Unlink(Link link)
    {
        lock (_lock)
            if (_link == link) _link = null;
    }

    private void Notify(byte[] message)
    {
        Link? link;
        lock (_lock) link = _link;
        link?.RaiseValue(message);
    }

    private async Task ReceiveAsync(Link link, byte[] message)
    {
        if (WriteTime > TimeSpan.Zero) await Task.Delay(WriteTime);
        lock (_lock)
        {
            if (_link != link) throw new IOException("the hub is out of reach");
            if (WritesToFail > 0)
            {
                WritesToFail--;
                throw new IOException("write failed");
            }
            _received.Add(message);
        }
        // Asked for battery reports
        if (message.AsSpan().SequenceEqual(new byte[] { 0x05, 0x00, 0x01, 0x06, 0x02 }))
            Notify([0x06, 0x00, 0x01, 0x06, 0x06, 87]);
        // Told to switch off or disconnect
        if (message is [_, _, 0x02, var action])
        {
            if (action == 0x01) IsInRange = false;
            Drop();
        }
    }

    private sealed class Link(SimulatedHub hub) : IBleDevice, IBleCharacteristic
    {
        public string Name => hub.Name;
        public string DeviceId => hub.Address.ToString("X12");
        public ulong BluetoothAddress => hub.Address;
        public bool IsConnected { get { lock (hub._lock) return hub._link == this; } }
        public Guid Uuid => GattConstants.Lpf2Characteristic;

        public event EventHandler? Disconnected;
        public event EventHandler<byte[]>? ValueChanged;

        public Task<IBleCharacteristic?> GetCharacteristicAsync(Guid serviceUuid, Guid characteristicUuid) =>
            Task.FromResult<IBleCharacteristic?>(characteristicUuid == Uuid ? this : null);

        public Task WriteAsync(byte[] data, bool withResponse = false) => hub.ReceiveAsync(this, data);
        public Task<byte[]> ReadAsync() => Task.FromResult(Array.Empty<byte>());

        public Task StartNotificationsAsync()
        {
            foreach (var (port, device) in hub.Attached)
                RaiseValue([0x0F, 0x00, 0x04, port, 0x01, (byte)device, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
            return Task.CompletedTask;
        }

        public Task StopNotificationsAsync() => Task.CompletedTask;
        public void RaiseDisconnected() => Disconnected?.Invoke(this, EventArgs.Empty);
        public void RaiseValue(byte[] message) => ValueChanged?.Invoke(this, message);
        public Task DisconnectAsync() { Dispose(); return Task.CompletedTask; }
        public void Dispose() => hub.Unlink(this);
    }

    private IReadOnlyList<(byte Port, PortDevice Device)> Attached => attached;
}
