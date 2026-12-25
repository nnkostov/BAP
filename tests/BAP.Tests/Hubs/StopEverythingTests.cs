namespace BAP.Tests.Hubs;

public sealed class StopEverythingTests : SimulatedHubTests
{
    [Fact]
    public async Task StopEverything_StopsAllHubsAndBlocksMovementUntilResume()
    {
        await JoinBoth();
        await Hub("Train").SetMotorSpeedAsync("A", 60);
        await Hub("Yard").SetMotorSpeedAsync("A", 40);

        Assert.Empty(await _manager.StopEverythingAsync());
        await Hub("Train").SetMotorSpeedAsync("A", 80);
        await Hub("Yard").ActivateSwitchAsync("A", left: true);
        await Task.Delay(1200); // past the brake release

        Assert.Equal([60, 127, 0], _train.MotorValues(0));
        Assert.Equal([40, 127, 0], _yard.MotorValues(0));
        Assert.Equal(0, Hub("Train").Hub.RegisteredPorts[0].Speed);

        _manager.Resume();
        await Task.Delay(100);
        Assert.Equal(0, _train.MotorValues(0)[^1]); // Resume alone moves nothing
        await Hub("Train").SetMotorSpeedAsync("A", 30);
        Assert.Equal(30, _train.MotorValues(0)[^1]);
    }

    [Fact]
    public async Task StopEverything_BeatsSpeedsStillWaitingToBeSent()
    {
        await JoinBoth();
        _train.WriteTime = TimeSpan.FromMilliseconds(100);
        var train = Hub("Train");
        for (int speed = 10; speed <= 90; speed += 10)
            _ = train.SetMotorSpeedAsync("A", speed);
        await Task.Delay(20);

        await _manager.StopEverythingAsync();
        await Task.Delay(400);

        // Only the write already under way got out before the stop
        Assert.InRange(_train.MotorValues(0).Count(v => v is not (0 or 127)), 0, 1);
        Assert.Equal(127, _train.MotorValues(0)[^1]);
    }

    [Fact]
    public async Task StopEverything_WhileManyCallersKeepDriving_EndsStopped()
    {
        await JoinBoth();
        _train.WriteTime = TimeSpan.FromMilliseconds(1);
        var train = Hub("Train");
        using var done = new CancellationTokenSource();
        var drivers = Enumerable.Range(1, 8).Select(i => Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                await train.SetMotorSpeedAsync("A", i * 10);
                await Task.Yield();
                Thread.Sleep(1); // blocked calls return at once, so don't hog the CPU
            }
        })).ToArray();

        for (int round = 0; round < 50; round++)
        {
            await Task.Delay(5);
            Assert.Empty(await _manager.StopEverythingAsync());
            int sent = _train.MotorValues(0).Count;
            await Task.Delay(5);
            Assert.All(_train.MotorValues(0).Skip(sent - 1), v => Assert.True(v is 0 or 127, $"moved at {v}"));
            _manager.Resume();
        }
        done.Cancel();
        await Task.WhenAll(drivers);
    }

    [Fact]
    public async Task Closing_StopsTheTrains()
    {
        await JoinBoth();
        await Hub("Train").SetMotorSpeedAsync("A", 60);
        await _manager.DisposeAsync();

        Assert.Equal(127, _train.MotorValues(0)[^1]);
        Assert.False(_train.IsLinked);
    }
}
