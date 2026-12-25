using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble.Protocol;

/// <summary>
/// PFx Brick protocol implementation. Uses a framed serial-over-BLE protocol
/// with [5B 5B 5B ... payload ... 5D 5D 5D] message framing and a 16-byte
/// action structure for motors, lights, and sound.
/// </summary>
public class PFxHubConnection : BleHubConnection
{
    private IBleCharacteristic? _rxCharacteristic;
    private IBleCharacteristic? _txCharacteristic;
    private volatile TaskCompletionSource<byte[]>? _rxTcs = new();

    // PFx command constants
    private const byte PfxCmdTestAction = 0x13;
    private const byte EvtMotorSpeedHiresMask = 0x3F;
    private const byte EvtMotorSpeedHires = 0x80;
    private const byte EvtMotorSpeedHiresRev = 0x40;
    private const byte EvtMotorOutputMask = 0x0F;
    private const byte EvtMotorSetSpd = 0x70;
    private const byte EvtLightfxOnOffToggle = 0x01;
    private const byte EvtTransitionOn = 0x01;
    private const byte EvtTransitionOff = 0x02;
    private const byte EvtSoundPlayOnce = 0x4;

    public PFxHubConnection(HubModel hub, IBleAdapter bleAdapter, ILogger<PFxHubConnection> logger, MotionGate? gate = null)
        : base(hub, bleAdapter, logger, gate) { }

    protected override async Task InitializeAsync(IBleDevice device)
    {
        _rxCharacteristic = await RequireCharacteristicAsync(
            device, GattConstants.PFxService, GattConstants.PFxRxCharacteristic);
        _txCharacteristic = await RequireCharacteristicAsync(
            device, GattConstants.PFxService, GattConstants.PFxTxCharacteristic);

        _rxCharacteristic.ValueChanged += OnRxValueChanged;
        await _rxCharacteristic.StartNotificationsAsync();
    }

    protected override Task<bool> SendMotorAsync(PortModel port, int speed, bool urgent)
    {
        double sf = Math.Clamp(speed, -100.0, 100.0) / 100.0 * 63.0;

        int si = (int)Math.Abs(sf) & EvtMotorSpeedHiresMask;
        si |= EvtMotorSpeedHires;
        if (sf < 0) si |= EvtMotorSpeedHiresRev;

        int m = PortToMask(port.Id) & EvtMotorOutputMask;
        m |= EvtMotorSetSpd;

        var action = new byte[16];
        action[1] = (byte)m;         // motorActionId
        action[2] = (byte)si;        // motorParam1
        return SendActionAsync(action, MotorKey(port), urgent, moves: speed != 0);
    }

    protected override Task SendLightAsync(PortModel port, int brightness)
    {
        port.Speed = brightness;
        return SendMotorAsync(port, brightness, urgent: false);
    }

    // PFx has no addressable LED
    public override Task SetLedColorAsync(SensorColor color) => Task.CompletedTask;

    protected override void OnClosed()
    {
        if (_rxCharacteristic != null)
            _rxCharacteristic.ValueChanged -= OnRxValueChanged;
        _rxCharacteristic = null;
        _txCharacteristic = null;
    }

    /// <summary>
    /// Toggle lights on/off for specified channels.
    /// </summary>
    public async Task SetLightFxToggleAsync(string channels, bool on)
    {
        var action = new byte[16];
        action[5] = PortToMask(channels);          // lightOutputMask
        action[4] = EvtLightfxOnOffToggle;          // lightFxId
        action[11] = on ? EvtTransitionOn : EvtTransitionOff; // lightParam4
        await SendActionAsync(action);
    }

    /// <summary>
    /// Play an audio file by ID.
    /// </summary>
    public async Task PlayAudioFileAsync(byte fileId)
    {
        var action = new byte[16];
        action[12] = EvtSoundPlayOnce;  // soundFxId
        action[13] = fileId;            // soundFileId
        await SendActionAsync(action);
    }

    // ── Protocol internals ──

    private Task<bool> SendActionAsync(byte[] action, string? key = null, bool urgent = false, bool moves = false)
    {
        // PFx framing: [5B 5B 5B] + command + action + [5D 5D 5D], in 20-byte BLE chunks
        byte[] framed = [0x5B, 0x5B, 0x5B, PfxCmdTestAction, .. action, 0x5D, 0x5D, 0x5D];
        return WriteAsync(_txCharacteristic, [.. framed.Chunk(20)], key: key, urgent: urgent, moves: moves);
    }

    private void OnRxValueChanged(object? sender, byte[] data)
    {
        _rxTcs?.TrySetResult(data);
    }

    /// <summary>
    /// Convert channel string ("A", "1,2,3") to PFx bitmask.
    /// </summary>
    internal static byte PortToMask(string channel)
    {
        int mask = 0;
        foreach (char c in channel)
        {
            mask |= c switch
            {
                '1' or 'A' or 'a' => 0x01,
                '2' or 'B' or 'b' => 0x02,
                '3' or 'C' or 'c' => 0x04,
                '4' or 'D' or 'd' => 0x08,
                '5' => 0x10,
                '6' => 0x20,
                '7' => 0x40,
                '8' => 0x80,
                _ => 0
            };
        }
        return (byte)mask;
    }
}
