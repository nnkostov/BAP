using BAP.Core.Enums;
using BAP.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BAP.Desktop.ViewModels;

public partial class PortViewModel : ObservableObject
{
    private readonly PortModel _port;
    public HubViewModel Hub { get; }
    private bool _isUpdatingFromHub;

    [ObservableProperty] private int _speed;
    [ObservableProperty] private string _colorLabel = "None";
    [ObservableProperty] private int _distance;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private PortFunction _function;

    public string Id => _port.Id;
    public int Value => _port.Value;
    public PortDevice Device => _port.Device;

    public bool IsMotor => Function is PortFunction.Motor or PortFunction.TrainMotor;
    public bool IsSwitch => Function is PortFunction.SwitchStandard or PortFunction.SwitchDoublecross or PortFunction.SwitchTrixBrix;
    public bool IsSensor => Function == PortFunction.Sensor;
    public bool IsLight => Function == PortFunction.Light;
    public bool HasUI => IsMotor || IsSwitch || IsSensor || IsLight || IsConnected && HasRole;

    public PortViewModel(PortModel port, HubViewModel parent)
    {
        _port = port;
        Hub = parent;
        _speed = port.Speed;
        _function = port.Function;
        _isConnected = port.Connected;
    }

    /// <summary>The roles a user can give a port that drives something.</summary>
    public static IReadOnlyList<PortRole> Roles { get; } =
    [
        new("Train", PortFunction.TrainMotor),
        new("Motor", PortFunction.Motor),
        new("Track switch", PortFunction.SwitchStandard),
        new("Double-cross switch", PortFunction.SwitchDoublecross),
        new("TrixBrix switch", PortFunction.SwitchTrixBrix),
        new("Light", PortFunction.Light),
        new("Sensor", PortFunction.Sensor),
        new("Not used", PortFunction.NotUsed)
    ];

    public PortRole? Role
    {
        get => Roles.FirstOrDefault(r => r.Function == Function);
        set
        {
            if (value == null || value.Function == Function) return;
            // Don't leave a motor running behind a control that can no longer stop it
            if (IsMotor || IsSwitch) Stop();
            Function = value.Function;
        }
    }

    /// <summary>Remote buttons and PFx sound and light channels have a fixed role.</summary>
    public bool HasRole => Role != null;

    partial void OnSpeedChanged(int value)
    {
        // Only a change made by the user is a command. Echoing the hub's own state back would restart motors.
        if (_isUpdatingFromHub) return;
        if (IsLight) Hub.SetLight(Id, value);
        else Hub.SetMotorSpeed(Id, value);
    }

    partial void OnIsConnectedChanged(bool value) => OnPropertyChanged(nameof(HasUI));

    partial void OnFunctionChanged(PortFunction value)
    {
        _port.Function = value;
        OnPropertyChanged(nameof(IsMotor));
        OnPropertyChanged(nameof(IsSwitch));
        OnPropertyChanged(nameof(IsSensor));
        OnPropertyChanged(nameof(IsLight));
        OnPropertyChanged(nameof(HasUI));
        OnPropertyChanged(nameof(Role));
        OnPropertyChanged(nameof(HasRole));
    }

    public void UpdateFromModel()
    {
        _isUpdatingFromHub = true;
        Speed = _port.Speed;
        _isUpdatingFromHub = false;
        IsConnected = _port.Connected;
        Function = _port.Function;
        Distance = _port.LatestDistance;
        ColorLabel = _port.LatestColor.ToString();
    }

    [RelayCommand]
    private void Stop()
    {
        // Always sent, even if the slider already reads 0
        Hub.StopMotor(Id);
        _isUpdatingFromHub = true;
        Speed = 0;
        _isUpdatingFromHub = false;
    }

    [RelayCommand]
    private void SwitchLeft() => Hub.ActivateSwitch(Id, left: true);

    [RelayCommand]
    private void SwitchRight() => Hub.ActivateSwitch(Id, left: false);
}

public sealed record PortRole(string Label, PortFunction Function);
