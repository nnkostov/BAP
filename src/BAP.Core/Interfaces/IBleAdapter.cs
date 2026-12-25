namespace BAP.Core.Interfaces;

/// <summary>
/// Platform-agnostic Bluetooth Low Energy adapter for scanning and connecting.
/// </summary>
public interface IBleAdapter
{
    /// <summary>
    /// False when this platform has no Bluetooth implementation.
    /// </summary>
    bool IsSupported => true;

    /// <summary>
    /// Start scanning for BLE devices.
    /// </summary>
    Task StartScanningAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Stop scanning for BLE devices.
    /// </summary>
    Task StopScanningAsync();

    /// <summary>
    /// Whether scanning is currently active.
    /// </summary>
    bool IsScanning { get; }

    /// <summary>
    /// Raised for every advertisement heard while scanning, so a device is reported repeatedly
    /// and its name, services and manufacturer data can arrive in separate events.
    /// </summary>
    event EventHandler<BleDeviceDiscoveredEventArgs> DeviceDiscovered;

    /// <summary>
    /// Raised when scanning ends by itself, for example because Bluetooth was turned off.
    /// The argument says why, in words a user can read.
    /// </summary>
    event EventHandler<string> ScanFailed;

    /// <summary>
    /// Connect to a specific BLE device by address.
    /// </summary>
    Task<IBleDevice?> ConnectAsync(ulong bluetoothAddress, CancellationToken cancellationToken = default);
}

public class BleDeviceDiscoveredEventArgs : EventArgs
{
    public required ulong BluetoothAddress { get; init; }
    public required string Name { get; init; }

    /// <summary>
    /// Manufacturer data without the two-byte company identifier.
    /// </summary>
    public byte[]? ManufacturerData { get; init; }
    public IReadOnlyList<Guid> ServiceUuids { get; init; } = [];
}
