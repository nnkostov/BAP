using BAP.Ble;
using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace BAP.Tests.Hubs;

/// <summary>
/// Two simulated hubs, a train and a yard, with a manager to find them.
/// </summary>
public abstract class SimulatedHubTests : IAsyncDisposable
{
    protected readonly SimulatedHub _train = new(1, "Train", (0, PortDevice.TrainMotor), (1, PortDevice.BoostDistance));
    protected readonly SimulatedHub _yard = new(2, "Yard", (0, PortDevice.BasicMotor));
    protected readonly MotionGate _gate = new();
    protected readonly SimulatedBleAdapter _adapter;
    protected readonly HubManager _manager;
    protected readonly List<HubMessage> _messages = [];

    protected SimulatedHubTests()
    {
        _adapter = new SimulatedBleAdapter([_train, _yard]);
        _manager = new HubManager(
            _adapter, new HubConnectionFactory(_adapter, NullLoggerFactory.Instance, _gate), _gate,
            NullLogger<HubManager>.Instance, TimeSpan.FromMilliseconds(50));
        _manager.Message += (_, m) => { lock (_messages) _messages.Add(m); };
    }

    public ValueTask DisposeAsync() => _manager.DisposeAsync();

    protected static async Task Until(Func<bool> condition, string what)
    {
        for (int i = 0; i < 500; i++)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        Assert.Fail($"Timed out waiting until {what}");
    }

    protected IHubConnection Hub(string name) => _manager.Hubs.Single(h => h.Hub.Name == name);

    protected async Task JoinBoth()
    {
        await _manager.StartScanAsync();
        await Until(() => _manager.Hubs.Count(h => h.IsConnected) == 2, "both hubs joined");
        // The brake applied on connecting is released after a second
        await Until(() => _train.MotorValues(0) is [.., 0] && _yard.MotorValues(0) is [.., 0], "start-up stops were sent");
        _train.ForgetReceived();
        _yard.ForgetReceived();
    }
}
