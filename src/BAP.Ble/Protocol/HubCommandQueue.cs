using BAP.Core.Interfaces;
using BAP.Core.Services;

namespace BAP.Ble.Protocol;

/// <summary>
/// Sends one hub's Bluetooth writes one at a time, in order.
/// A newer command replaces a waiting one with the same key, so an old speed is never
/// sent after a newer one was chosen. Urgent commands (stops) go ahead of everything waiting.
/// </summary>
internal sealed class HubCommandQueue
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(50);

    private readonly object _lock = new();
    private readonly LinkedList<Command> _urgent = [];
    private readonly LinkedList<Command> _normal = [];
    private readonly MotionGate _gate;
    private readonly Action<Exception> _onFailure;
    private Task _pump = Task.CompletedTask;
    private bool _pumping;
    private bool _closed;

    public HubCommandQueue(MotionGate gate, Action<Exception> onFailure)
    {
        _gate = gate;
        _onFailure = onFailure;
    }

    private sealed record Command(
        IBleCharacteristic Characteristic, IReadOnlyList<byte[]> Packets, bool WithResponse, string? Key, bool Moves)
    {
        public TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// Queue a write. The result is true once sent, and false if it was replaced by a newer
    /// command, blocked by the motion gate, or lost with the connection.
    /// </summary>
    /// <param name="moves">True if the command could set something in motion.</param>
    public Task<bool> EnqueueAsync(
        IBleCharacteristic characteristic, IReadOnlyList<byte[]> packets, bool withResponse = false,
        string? key = null, bool urgent = false, bool moves = false)
    {
        var command = new Command(characteristic, packets, withResponse, key, moves);
        lock (_lock)
        {
            if (_closed) return Task.FromResult(false);

            if (key != null)
            {
                Remove(_normal, key);
                if (urgent) Remove(_urgent, key);
            }
            (urgent ? _urgent : _normal).AddLast(command);

            if (!_pumping)
            {
                _pumping = true;
                _pump = Task.Run(PumpAsync);
            }
        }
        return command.Done.Task;
    }

    /// <summary>
    /// Wait until everything queued so far has been sent, or the timeout passes.
    /// </summary>
    public async Task DrainAsync(TimeSpan timeout)
    {
        Task pump;
        lock (_lock) pump = _pump;
        await Task.WhenAny(pump, Task.Delay(timeout));
    }

    public void Close()
    {
        List<Command> abandoned;
        lock (_lock)
        {
            _closed = true;
            abandoned = [.. _urgent, .. _normal];
            _urgent.Clear();
            _normal.Clear();
        }
        foreach (var command in abandoned)
            command.Done.TrySetResult(false);
    }

    private static void Remove(LinkedList<Command> list, string key)
    {
        for (var node = list.First; node != null; node = node.Next)
        {
            if (node.Value.Key != key) continue;
            list.Remove(node);
            node.Value.Done.TrySetResult(false);
            return;
        }
    }

    private async Task PumpAsync()
    {
        while (true)
        {
            Command command;
            lock (_lock)
            {
                var list = _urgent.Count > 0 ? _urgent : _normal;
                if (list.First == null)
                {
                    _pumping = false;
                    return;
                }
                command = list.First.Value;
                list.RemoveFirst();
            }

            try
            {
                command.Done.TrySetResult(await SendAsync(command));
            }
            catch (Exception ex)
            {
                Close();
                command.Done.TrySetResult(false);
                _onFailure(ex);
                return;
            }
        }
    }

    private async Task<bool> SendAsync(Command command)
    {
        for (int attempt = 0; ; attempt++)
        {
            // Checked right before writing: a stop is queued after the gate closes, so it always
            // follows any movement that got through here.
            if (command.Moves && _gate.IsClosed) return false;

            try
            {
                foreach (var packet in command.Packets)
                    await command.Characteristic.WriteAsync(packet, command.WithResponse).WaitAsync(WriteTimeout);
                return true;
            }
            catch (Exception ex) when (attempt == 0 && ex is not TimeoutException)
            {
                await Task.Delay(RetryDelay);
            }
        }
    }
}
