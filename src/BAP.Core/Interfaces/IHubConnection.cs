using BAP.Core.Enums;
using BAP.Core.Models;

namespace BAP.Core.Interfaces;

/// <summary>
/// Represents an active connection to a LEGO hub.
/// Provides high-level motor/sensor/LED operations abstracted over the specific protocol.
/// </summary>
public interface IHubConnection : IAsyncDisposable
{
    HubModel Hub { get; }
    bool IsConnected { get; }

    Task ConnectAsync(CancellationToken cancellationToken = default);

    /// <param name="powerOff">Also switch the hub off, on hubs that support it.</param>
    Task DisconnectAsync(bool powerOff = false);

    /// <summary>
    /// Drive a motor from -100 to 100. Ignored while <see cref="Services.MotionGate"/> is closed.
    /// </summary>
    Task SetMotorSpeedAsync(string port, int speed);
    Task SetLightBrightnessAsync(string port, int brightness);
    Task SetLedColorAsync(SensorColor color);
    Task StopMotorAsync(string port, bool brake = false);

    /// <summary>
    /// Pulse a track switch motor to one side, using the timing for the port's switch type.
    /// </summary>
    Task ActivateSwitchAsync(string port, bool left);

    /// <summary>
    /// Stop every motor on this hub ahead of anything still queued. Lights stay on.
    /// Returns false if the hub could not be told to stop.
    /// </summary>
    Task<bool> StopAllMotorsAsync();

    event EventHandler<HubColorEventArgs> ColorTriggered;
    event EventHandler<HubDistanceEventArgs> DistanceTriggered;
    event EventHandler<HubRemoteButtonEventArgs> RemoteButtonTriggered;
    event EventHandler<HubBatteryEventArgs> BatteryUpdated;
    event EventHandler<HubPortEventArgs> PortUpdated;

    /// <summary>
    /// Raised once when the connection is lost without being asked to close.
    /// </summary>
    event EventHandler Disconnected;
}

public class HubColorEventArgs : EventArgs
{
    public required string PortId { get; init; }
    public required SensorColor Color { get; init; }
}

public class HubDistanceEventArgs : EventArgs
{
    public required string PortId { get; init; }
    public required int Distance { get; init; }
}

public class HubRemoteButtonEventArgs : EventArgs
{
    public string? PortId { get; init; }
    public required RemoteButton Button { get; init; }
}

public class HubBatteryEventArgs : EventArgs
{
    public double BatteryLevel { get; init; }
    public double BatteryVoltage { get; init; }
}

public class HubPortEventArgs : EventArgs
{
    public required string PortId { get; init; }
    public required bool Connected { get; init; }
    public required PortDevice Device { get; init; }
}
