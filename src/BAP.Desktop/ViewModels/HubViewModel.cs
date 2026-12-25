using System.Collections.ObjectModel;
using Avalonia.Threading;
using BAP.Ble;
using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BAP.Desktop.ViewModels;

public partial class HubViewModel : ObservableObject
{
    private readonly HubModel _hub;
    private readonly HubManager _manager;
    private readonly IHubConnection? _connection;

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDrive))]
    private bool _isConnected;

    /// <summary>False while "Stop everything" is in force.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDrive))]
    private bool _isMotionAllowed = true;

    [ObservableProperty] private double _batteryLevel;
    [ObservableProperty] private double _batteryVoltage;
    [ObservableProperty] private SensorColor _ledColor;

    public HubType Type => _hub.Type;
    public string TypeName => _hub.Type.ToString();
    public ObservableCollection<PortViewModel> Ports { get; } = [];

    public bool CanDrive => IsConnected && IsMotionAllowed;
    public bool HasBattery => BatteryLevel > 0;

    /// <summary>LEGO's own train and Boost hubs switch off when told to disconnect.</summary>
    public bool CanPowerOff => Type is HubType.PoweredUpHub or HubType.BoostMoveHub or HubType.PoweredUpRemote;
    public string DisconnectLabel => CanPowerOff ? "Turn off" : "Disconnect";

    public HubViewModel(HubModel hub, HubManager manager, IHubConnection? connection)
    {
        _manager = manager;
        _connection = connection;
        _hub = hub;
        _name = hub.Name;
        _ledColor = hub.LedColor;
        _isConnected = hub.IsConnected;
        _batteryLevel = hub.BatteryLevel;

        foreach (var port in hub.RegisteredPorts)
            Ports.Add(new PortViewModel(port, this));

        if (connection == null) return;
        connection.BatteryUpdated += OnHubReport;
        connection.PortUpdated += OnHubReport;
        connection.ColorTriggered += OnHubReport;
        connection.DistanceTriggered += OnHubReport;
    }

    public void Detach()
    {
        if (_connection == null) return;
        _connection.BatteryUpdated -= OnHubReport;
        _connection.PortUpdated -= OnHubReport;
        _connection.ColorTriggered -= OnHubReport;
        _connection.DistanceTriggered -= OnHubReport;
    }

    // Raised on Bluetooth threads
    private void OnHubReport(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateFromModel);

    partial void OnBatteryLevelChanged(double value) => OnPropertyChanged(nameof(HasBattery));

    public HubModel Model => _hub;

    partial void OnNameChanged(string value)
    {
        _hub.Name = value;
    }

    partial void OnLedColorChanged(SensorColor value)
    {
        _hub.LedColor = value;
        if (_connection != null)
            _ = _connection.SetLedColorAsync(value);
    }

    [RelayCommand]
    private async Task Disconnect()
    {
        if (_connection != null)
            await _manager.DisconnectAsync(_connection, CanPowerOff);
    }

    [RelayCommand]
    private async Task StopAll()
    {
        if (_connection != null)
            await _connection.StopAllMotorsAsync();
        UpdateFromModel();
    }

    internal void SetMotorSpeed(string portId, int speed) => _ = _connection?.SetMotorSpeedAsync(portId, speed);

    internal void SetLight(string portId, int brightness) => _ = _connection?.SetLightBrightnessAsync(portId, brightness);

    internal void StopMotor(string portId) => _ = _connection?.StopMotorAsync(portId, brake: true);

    internal void ActivateSwitch(string portId, bool left) => _ = _connection?.ActivateSwitchAsync(portId, left);

    public void UpdateFromModel()
    {
        IsConnected = _hub.IsConnected;
        BatteryLevel = _hub.BatteryLevel;
        BatteryVoltage = _hub.BatteryVoltage;
        foreach (var port in Ports)
            port.UpdateFromModel();
    }
}
