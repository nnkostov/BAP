using System.Runtime.InteropServices.WindowsRuntime;
using BAP.Core.Interfaces;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;

namespace BAP.Ble.Windows;

internal sealed class WindowsBleCharacteristic(GattCharacteristic characteristic) : IBleCharacteristic
{
    public event EventHandler<byte[]>? ValueChanged;

    public Guid Uuid => characteristic.Uuid;

    public async Task WriteAsync(byte[] data, bool withResponse = false)
    {
        var result = await characteristic.WriteValueWithResultAsync(
            data.AsBuffer(),
            withResponse ? GattWriteOption.WriteWithResponse : GattWriteOption.WriteWithoutResponse);
        ThrowIfFailed(result.Status);
    }

    public async Task<byte[]> ReadAsync()
    {
        var result = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached);
        ThrowIfFailed(result.Status);
        return result.Value.ToArray();
    }

    public async Task StartNotificationsAsync()
    {
        // Listen first, so the messages a hub sends straight away aren't missed
        characteristic.ValueChanged += OnValueChanged;
        bool notifies = characteristic.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify);
        await ConfigureAsync(notifies
            ? GattClientCharacteristicConfigurationDescriptorValue.Notify
            : GattClientCharacteristicConfigurationDescriptorValue.Indicate);
    }

    public async Task StopNotificationsAsync()
    {
        characteristic.ValueChanged -= OnValueChanged;
        await ConfigureAsync(GattClientCharacteristicConfigurationDescriptorValue.None);
    }

    private async Task ConfigureAsync(GattClientCharacteristicConfigurationDescriptorValue value) =>
        ThrowIfFailed(await characteristic.WriteClientCharacteristicConfigurationDescriptorAsync(value));

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args) =>
        ValueChanged?.Invoke(this, args.CharacteristicValue.ToArray());

    private static void ThrowIfFailed(GattCommunicationStatus status)
    {
        if (status != GattCommunicationStatus.Success)
            throw new IOException(WindowsBleDevice.Describe(status));
    }
}
