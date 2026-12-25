using BAP.Core.Enums;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using BAP.Core.Services;
using Microsoft.Extensions.Logging;

namespace BAP.Ble;

public enum HubMessageLevel { Info, Success, Warning, Error }

public sealed record HubMessage(string Text, HubMessageLevel Level);

/// <summary>
/// Finds hubs, keeps them connected, rejoins the ones that drop out, and stops them all.
/// Events are raised on background threads.
/// </summary>
public sealed class HubManager : IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    private readonly IBleAdapter _adapter;
    private readonly IHubConnectionFactory _factory;
    private readonly MotionGate _gate;
    private readonly ILogger<HubManager> _logger;
    private readonly TimeSpan _retryDelay;

    private readonly object _lock = new();
    private readonly SemaphoreSlim _connecting = new(1, 1);
    private readonly SemaphoreSlim _scanSwitch = new(1, 1);
    private readonly Dictionary<ulong, IHubConnection> _hubs = [];
    private readonly Dictionary<ulong, Sighting> _sightings = [];
    private readonly HashSet<ulong> _lost = [];
    private readonly HashSet<ulong> _turnedAway = [];
    private bool _userScan;
    private bool _disposed;

    /// <summary>What we've pieced together about a device from its advertisements.</summary>
    private sealed class Sighting
    {
        public string Name = string.Empty;
        public readonly HashSet<Guid> Services = [];
        public byte[]? ManufacturerData;
        public bool IsConnecting;
        public DateTime NotBefore;
    }

    public HubManager(
        IBleAdapter adapter, IHubConnectionFactory factory, MotionGate gate, ILogger<HubManager> logger)
        : this(adapter, factory, gate, logger, TimeSpan.FromSeconds(5)) { }

    internal HubManager(
        IBleAdapter adapter, IHubConnectionFactory factory, MotionGate gate, ILogger<HubManager> logger,
        TimeSpan retryDelay)
    {
        _adapter = adapter;
        _factory = factory;
        _gate = gate;
        _logger = logger;
        _retryDelay = retryDelay;
        _adapter.DeviceDiscovered += OnDeviceDiscovered;
        _adapter.ScanFailed += OnScanFailed;
    }

    /// <summary>A hub joined for the first time.</summary>
    public event EventHandler<IHubConnection>? HubAdded;

    /// <summary>A known hub connected or disconnected.</summary>
    public event EventHandler<IHubConnection>? HubChanged;

    public event EventHandler<HubMessage>? Message;

    /// <summary>Scanning for new hubs started or stopped.</summary>
    public event EventHandler? ScanningChanged;

    /// <summary>Whether the user is looking for new hubs, as opposed to a lost one being rejoined.</summary>
    public bool IsScanning { get { lock (_lock) return _userScan; } }

    public bool IsStopped => _gate.IsClosed;

    public IReadOnlyList<IHubConnection> Hubs { get { lock (_lock) return [.. _hubs.Values]; } }

    // ── Scanning ──

    public async Task StartScanAsync()
    {
        if (!_adapter.IsSupported)
        {
            Say("Bluetooth only works on Windows for now", HubMessageLevel.Warning);
            return;
        }
        lock (_lock)
        {
            _userScan = true;
            _turnedAway.Clear();
            foreach (var sighting in _sightings.Values)
                sighting.NotBefore = default;
        }
        if (await UpdateScannerAsync())
            Say("Scanning. Switch on a hub and it will join by itself");
        ScanningChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task StopScanAsync()
    {
        lock (_lock) _userScan = false;
        await UpdateScannerAsync();
        Say("Scanning stopped");
        ScanningChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Run the radio scan while the user is scanning or a lost hub needs to be rejoined.
    /// </summary>
    private async Task<bool> UpdateScannerAsync()
    {
        await _scanSwitch.WaitAsync();
        try
        {
            bool wanted;
            lock (_lock) wanted = !_disposed && (_userScan || _lost.Count > 0);
            if (wanted && !_adapter.IsScanning) await _adapter.StartScanningAsync();
            else if (!wanted && _adapter.IsScanning) await _adapter.StopScanningAsync();
            return true;
        }
        catch (Exception ex)
        {
            OnScanFailed(this, ex.Message);
            return false;
        }
        finally
        {
            _scanSwitch.Release();
        }
    }

    private void OnScanFailed(object? sender, string reason)
    {
        lock (_lock) _userScan = false;
        Say($"Bluetooth scanning stopped: {reason}", HubMessageLevel.Error);
        ScanningChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDeviceDiscovered(object? sender, BleDeviceDiscoveredEventArgs e)
    {
        IHubConnection? known;
        HubType? type;
        Sighting? sighting;
        lock (_lock)
        {
            if (_disposed) return;
            if (!_sightings.TryGetValue(e.BluetoothAddress, out sighting))
                _sightings[e.BluetoothAddress] = sighting = new Sighting();
            if (e.Name.Length > 0) sighting.Name = e.Name;
            sighting.Services.UnionWith(e.ServiceUuids);
            sighting.ManufacturerData = e.ManufacturerData ?? sighting.ManufacturerData;

            if (sighting.IsConnecting || DateTime.UtcNow < sighting.NotBefore) return;

            if (_hubs.TryGetValue(e.BluetoothAddress, out known))
            {
                bool wanted = _lost.Contains(e.BluetoothAddress) ||
                              _userScan && !_turnedAway.Contains(e.BluetoothAddress);
                if (known.IsConnected || !wanted) return;
                type = known.Hub.Type;
            }
            else
            {
                if (!_userScan) return;
                type = HubIdentifier.Identify(sighting.Name, sighting.Services, sighting.ManufacturerData);
                if (type == null) return;
            }
            sighting.IsConnecting = true;
        }

        _ = Task.Run(() => JoinAsync(e.BluetoothAddress, sighting, type.Value, known));
    }

    private async Task JoinAsync(ulong address, Sighting sighting, HubType type, IHubConnection? known)
    {
        await _connecting.WaitAsync();
        string name = known?.Hub.Name ?? (sighting.Name.Length > 0 ? sighting.Name : $"{type} {address & 0xFFFF:X4}");
        try
        {
            Say($"Connecting to {name}...");
            var connection = known ?? _factory.Create(new HubModel
            {
                Name = name,
                DeviceId = address.ToString("X12"),
                BluetoothAddress = address,
                Type = type,
                RegisteredPorts = HubPortDefaults.Create(type)
            });
            if (known == null) connection.Disconnected += OnHubLost;

            using (var timeout = new CancellationTokenSource(ConnectTimeout))
                await connection.ConnectAsync(timeout.Token);

            bool keep;
            lock (_lock)
            {
                // The project may have been swapped while we were connecting
                keep = !_disposed && (known == null || _hubs.ContainsValue(known));
                if (keep)
                {
                    _hubs[address] = connection;
                    if (connection.IsConnected) _lost.Remove(address);
                }
            }
            if (!keep)
            {
                await connection.DisconnectAsync();
                return;
            }
            (known == null ? HubAdded : HubChanged)?.Invoke(this, connection);
            Say($"{name} is connected", HubMessageLevel.Success);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not connect to {HubName}", name);
            string reason = ex is OperationCanceledException ? "it did not answer in time" : ex.Message;
            Say($"Could not connect to {name}: {reason}. Trying again shortly", HubMessageLevel.Warning);
            lock (_lock) sighting.NotBefore = DateTime.UtcNow + _retryDelay;
        }
        finally
        {
            lock (_lock) sighting.IsConnecting = false;
            _connecting.Release();
        }
        await UpdateScannerAsync();
    }

    private void OnHubLost(object? sender, EventArgs e)
    {
        var connection = (IHubConnection)sender!;
        lock (_lock)
        {
            if (_disposed || _hubs.TryGetValue(connection.Hub.BluetoothAddress, out var current) && current != connection)
                return;
            _lost.Add(connection.Hub.BluetoothAddress);
        }
        Say($"Lost contact with {connection.Hub.Name}. It may still be moving. Rejoining when it's back in range",
            HubMessageLevel.Error);
        HubChanged?.Invoke(this, connection);
        _ = UpdateScannerAsync();
    }

    // ── Stopping ──

    /// <summary>
    /// Stop every motor on every hub and keep them stopped until <see cref="Resume"/>.
    /// Returns the hubs that could not be told to stop.
    /// </summary>
    public async Task<IReadOnlyList<IHubConnection>> StopEverythingAsync()
    {
        _gate.Close();
        var hubs = Hubs;
        List<IHubConnection> outOfReach;
        lock (_lock)
            outOfReach = [.. _hubs.Where(h => _lost.Contains(h.Key)).Select(h => h.Value)];

        var results = await Task.WhenAll(hubs.Where(h => h.IsConnected)
            .Select(async hub => (hub, stopped: await hub.StopAllMotorsAsync())));
        return [.. outOfReach.Union(results.Where(r => !r.stopped).Select(r => r.hub))];
    }

    public void Resume() => _gate.Open();

    // ── Disconnecting ──

    public async Task DisconnectAsync(IHubConnection connection, bool powerOff)
    {
        lock (_lock)
        {
            // Don't let the running scan pull it straight back in
            _turnedAway.Add(connection.Hub.BluetoothAddress);
            _lost.Remove(connection.Hub.BluetoothAddress);
        }
        await connection.DisconnectAsync(powerOff);
        HubChanged?.Invoke(this, connection);
        Say($"{connection.Hub.Name} disconnected");
        await UpdateScannerAsync();
    }

    /// <summary>
    /// Let go of the current hubs and expect the project's hubs instead.
    /// Returns a connection for each hub in the project that can have one.
    /// </summary>
    public async Task<IReadOnlyList<IHubConnection>> UseProjectAsync(TrainProjectModel project)
    {
        await ReleaseAllAsync();
        lock (_lock)
        {
            foreach (var hub in project.RegisteredTrains)
            {
                if (hub.BluetoothAddress == 0 || hub.Type == HubType.EV3) continue;
                var connection = _factory.Create(hub);
                connection.Disconnected += OnHubLost;
                _hubs[hub.BluetoothAddress] = connection;
            }
            return [.. _hubs.Values];
        }
    }

    private async Task ReleaseAllAsync()
    {
        List<IHubConnection> hubs;
        lock (_lock)
        {
            hubs = [.. _hubs.Values];
            _hubs.Clear();
            _lost.Clear();
            _turnedAway.Clear();
        }
        await Task.WhenAll(hubs.Select(async hub =>
        {
            hub.Disconnected -= OnHubLost;
            await hub.DisconnectAsync();
        }));
        await UpdateScannerAsync();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _userScan = false;
        }
        _gate.Close();
        _adapter.DeviceDiscovered -= OnDeviceDiscovered;
        await ReleaseAllAsync();
    }

    private void Say(string text, HubMessageLevel level = HubMessageLevel.Info) =>
        Message?.Invoke(this, new HubMessage(text, level));
}
