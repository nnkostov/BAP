using BAP.Core.Enums;
using BAP.Core.Interfaces;

namespace BAP.Tests.Hubs;

public sealed class MotorCommandTests : SimulatedHubTests
{
    [Fact]
    public async Task Sensor_ReportsColor()
    {
        await JoinBoth();
        var seen = new TaskCompletionSource<HubColorEventArgs>();
        Hub("Train").ColorTriggered += (_, e) => seen.TrySetResult(e);

        _train.SeeColor(1, SensorColor.Red);

        var color = await seen.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(("B", SensorColor.Red), (color.PortId, color.Color));
    }

    [Fact]
    public async Task DraggingASlider_SendsTheNewestSpeedAndSkipsStaleOnes()
    {
        await JoinBoth();
        _train.WriteTime = TimeSpan.FromMilliseconds(30);
        var train = Hub("Train");

        await Task.WhenAll(Enumerable.Range(1, 100).Select(s => train.SetMotorSpeedAsync("A", s)));

        Assert.Equal(100, _train.MotorValues(0)[^1]);
        Assert.InRange(_train.MotorValues(0).Count, 1, 3);
    }

    [Fact]
    public async Task RestartingSoonAfterAStop_KeepsRunning()
    {
        // The original app's leftover brake timer stopped the train again
        await JoinBoth();
        var train = Hub("Train");
        await train.SetMotorSpeedAsync("A", 60);
        await train.StopMotorAsync("A", brake: true);
        await Task.Delay(400);
        await train.SetMotorSpeedAsync("A", 60);
        await Task.Delay(1000);

        Assert.Equal([60, 127, 60], _train.MotorValues(0));
    }

    [Fact]
    public async Task OneFailedWrite_IsRetried_ButTwoMeanTheHubIsLost()
    {
        await JoinBoth();
        _train.WritesToFail = 1;
        await Hub("Train").SetMotorSpeedAsync("A", 50);
        Assert.Equal([50], _train.MotorValues(0));
        Assert.True(Hub("Train").IsConnected);

        _train.WritesToFail = 2;
        await Hub("Train").SetMotorSpeedAsync("A", 70);
        await Until(() => { lock (_messages) return _messages.Any(m => m.Text.StartsWith("Lost contact with Train")); }, "the loss was reported");
        await Until(() => Hub("Train").IsConnected, "the hub rejoined");
    }

    [Fact]
    public async Task ActivateSwitch_PulsesAndReleases()
    {
        await JoinBoth();
        var yard = Hub("Yard");
        yard.Hub.RegisteredPorts[0].Function = PortFunction.SwitchTrixBrix;

        await yard.ActivateSwitchAsync("A", left: true);
        await Until(() => _yard.MotorValues(0).Count == 2, "the pulse ended");

        Assert.Equal([-40, 0], _yard.MotorValues(0));
        Assert.Equal(-40, yard.Hub.RegisteredPorts[0].TargetSpeed);
    }
}
