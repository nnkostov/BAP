using BAP.Core.Interfaces;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BAP.Ble.Windows;

internal sealed class WindowsBleDevice : IBleDevice
{
    // The original app waited this long before talking to a hub it had just reached.
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(1);

    private readonly BluetoothLEDevice _device;
    private readonly IReadOnlyList<GattDeviceService> _services;
    private int _disposed;

    public event EventHandler? Disconnected;

    private WindowsBleDevice(BluetoothLEDevice device, IReadOnlyList<GattDeviceService> services)
    {
        _device = device;
        _services = services;
        Name = device.Name;
        DeviceId = device.DeviceId;
        BluetoothAddress = device.BluetoothAddress;
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;
    }

    public string Name { get; }
    public string DeviceId { get; }
    public ulong BluetoothAddress { get; }

    public bool IsConnected =>
        Volatile.Read(ref _disposed) == 0 && _device.ConnectionStatus == BluetoothConnectionStatus.Connected;

    /// <summary>
    /// Windows only links to the device once something asks for its services.
    /// </summary>
    public static async Task<WindowsBleDevice> OpenAsync(BluetoothLEDevice device, CancellationToken cancellationToken)
    {
        IReadOnlyList<GattDeviceService> services = [];
        try
        {
            var result = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached).AsTask(cancellationToken);
            services = result.Services ?? services;
            if (result.Status != GattCommunicationStatus.Success)
                throw new IOException(Describe(result.Status));
            await Task.Delay(SettleTime, cancellationToken);
            return new WindowsBleDevice(device, services);
        }
        catch
        {
            foreach (var service in services) service.Dispose();
            device.Dispose();
            throw;
        }
    }

    public async Task<IBleCharacteristic?> GetCharacteristicAsync(Guid serviceUuid, Guid characteristicUuid)
    {
        var service = _services.FirstOrDefault(s => s.Uuid == serviceUuid);
        if (service == null) return null;

        var result = await service.GetCharacteristicsForUuidAsync(characteristicUuid, BluetoothCacheMode.Uncached);
        if (result.Status != GattCommunicationStatus.Success)
            throw new IOException(Describe(result.Status));
        return result.Characteristics.FirstOrDefault() is { } characteristic
            ? new WindowsBleCharacteristic(characteristic)
            : null;
    }

    public Task DisconnectAsync()
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _device.ConnectionStatusChanged -= OnConnectionStatusChanged;

        // Windows keeps the link open until every service is released as well
        foreach (var service in _services) service.Dispose();
        _device.Dispose();
    }

    internal static string Describe(GattCommunicationStatus status) => status switch
    {
        GattCommunicationStatus.Unreachable => "the hub is out of reach",
        GattCommunicationStatus.AccessDenied => "Windows denied access to the hub, or another app is using it",
        _ => $"Bluetooth error ({status})"
    };

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected)
            Disconnected?.Invoke(this, EventArgs.Empty);
    }
}
