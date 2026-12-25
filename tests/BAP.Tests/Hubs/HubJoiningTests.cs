using BAP.Ble;
using BAP.Core.Enums;
using BAP.Core.Models;

namespace BAP.Tests.Hubs;

public sealed class HubJoiningTests : SimulatedHubTests
{
    [Fact]
    public async Task Scan_JoinsHubsAndLearnsTheirPorts()
    {
        await JoinBoth();

        var hub = Hub("Train").Hub;
        Assert.Equal(HubType.PoweredUpHub, hub.Type);
        Assert.Equal(1ul, hub.BluetoothAddress);
        Assert.Equal(87, hub.BatteryLevel);
        Assert.Equal("A", hub.TrainMotorPort);
        Assert.Equal(PortFunction.TrainMotor, hub.RegisteredPorts[0].Function);
        Assert.Equal(PortFunction.Sensor, hub.RegisteredPorts[1].Function);
        Assert.False(hub.RegisteredPorts[2].Connected);
    }

    [Fact]
    public async Task WithoutAScan_NothingJoins()
    {
        await Task.Delay(200);
        Assert.Empty(_manager.Hubs);
    }

    [Fact]
    public async Task LostHub_IsNoticedAndRejoinsStopped()
    {
        await JoinBoth();
        await _manager.StopScanAsync();
        await Hub("Train").SetMotorSpeedAsync("A", 60);

        _train.GoOutOfRange();
        await Until(() => !Hub("Train").IsConnected, "the drop was noticed");
        Assert.Equal(0, Hub("Train").Hub.RegisteredPorts[0].Speed);
        Assert.Contains(await _manager.StopEverythingAsync(), h => h.Hub.Name == "Train");
        _train.ForgetReceived();

        _train.ComeBack();
        await Until(() => Hub("Train").IsConnected, "the hub rejoined");

        Assert.Equal(2, _manager.Hubs.Count);
        Assert.NotEmpty(_train.MotorValues(0));
        Assert.All(_train.MotorValues(0), v => Assert.True(v is 0 or 127));
        await Until(() => !_adapter.IsScanning, "the radio scan ended once nothing was missing");
    }

    [Fact]
    public async Task Disconnecting_IsNotReportedAsALossAndSticksDuringAScan()
    {
        await JoinBoth();
        await _manager.DisconnectAsync(Hub("Yard"), powerOff: false);
        await Task.Delay(300);

        Assert.False(Hub("Yard").IsConnected);
        lock (_messages) Assert.DoesNotContain(_messages, m => m.Text.StartsWith("Lost contact"));
    }

    [Fact]
    public async Task OpeningAProject_ReusesItsHubsWhenTheyAppear()
    {
        var saved = new HubModel
        {
            Name = "My express", BluetoothAddress = 1, Type = HubType.PoweredUpHub,
            RegisteredPorts = HubPortDefaults.Create(HubType.PoweredUpHub)
        };
        saved.RegisteredPorts[0].Function = PortFunction.SwitchStandard;

        await _manager.UseProjectAsync(new TrainProjectModel { RegisteredTrains = [saved] });
        await _manager.StartScanAsync();
        await Until(() => _manager.Hubs.Count(h => h.IsConnected) == 2, "both hubs joined");

        Assert.Same(saved, Hub("My express").Hub);
        Assert.Equal(PortFunction.SwitchStandard, saved.RegisteredPorts[0].Function); // the user's choice stays
    }

    [Fact]
    public async Task ScanFailure_IsReportedAndEndsTheScan()
    {
        await _manager.StartScanAsync();
        _adapter.FailScan("Bluetooth was turned off");

        Assert.False(_manager.IsScanning);
        lock (_messages) Assert.Contains(_messages, m => m.Level == HubMessageLevel.Error && m.Text.Contains("turned off"));
    }
}
