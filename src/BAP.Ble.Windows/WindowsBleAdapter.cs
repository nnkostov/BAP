using System.Runtime.InteropServices.WindowsRuntime;
using BAP.Core.Interfaces;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Radios;

namespace BAP.Ble.Windows;

/// <summary>
/// Bluetooth LE scanning and connecting through the Windows (WinRT) API.
/// </summary>
public sealed class WindowsBleAdapter : IBleAdapter
{
    private readonly BluetoothLEAdvertisementWatcher _watcher = new()
    {
        ScanningMode = BluetoothLEScanningMode.Active
    };

    public event EventHandler<BleDeviceDiscoveredEventArgs>? DeviceDiscovered;
    public event EventHandler<string>? ScanFailed;

    public WindowsBleAdapter()
    {
        _watcher.Received += OnReceived;
        _watcher.Stopped += OnStopped;
    }

    public bool IsScanning => _watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started;

    public async Task StartScanningAsync(CancellationToken cancellationToken = default)
    {
        var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(cancellationToken);
        if (adapter is not { IsLowEnergySupported: true })
            throw new InvalidOperationException("this PC has no Bluetooth LE adapter");

        var radio = await adapter.GetRadioAsync().AsTask(cancellationToken);
        if (radio != null && radio.State != RadioState.On)
            throw new InvalidOperationException("Bluetooth is turned off in Windows");

        _watcher.Start();
    }

    public Task StopScanningAsync()
    {
        _watcher.Stop();
        return Task.CompletedTask;
    }

    public async Task<IBleDevice?> ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default)
    {
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(bluetoothAddress).AsTask(cancellationToken);
        return device == null ? null : await WindowsBleDevice.OpenAsync(device, cancellationToken);
    }

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        DeviceDiscovered?.Invoke(this, new BleDeviceDiscoveredEventArgs
        {
            BluetoothAddress = args.BluetoothAddress,
            Name = args.Advertisement.LocalName ?? string.Empty,
            ManufacturerData = args.Advertisement.ManufacturerData.FirstOrDefault()?.Data.ToArray(),
            ServiceUuids = [.. args.Advertisement.ServiceUuids]
        });
    }

    private void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        // Success means we stopped it ourselves
        if (args.Error == BluetoothError.Success) return;
        ScanFailed?.Invoke(this, args.Error == BluetoothError.RadioNotAvailable
            ? "Bluetooth was turned off"
            : $"Windows reported {args.Error}");
    }
}
