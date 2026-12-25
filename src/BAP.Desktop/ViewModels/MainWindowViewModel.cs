using System.Collections.ObjectModel;
using Avalonia.Threading;
using BAP.Ble;
using BAP.Core.Interfaces;
using BAP.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BAP.Desktop.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private readonly IProjectRepository _projectRepository;
    private readonly HubManager _hubManager;
    private readonly ConsoleViewModel _console;

    private TrainProjectModel _project = new();

    [ObservableProperty] private string _title = "Brick Automation Project";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanLabel))]
    private bool _isScanning;

    [ObservableProperty] private bool _isStopped;

    public string ScanLabel => IsScanning ? "Stop scan" : "Scan";
    public int ConnectedHubCount => Hubs.Count(h => h.IsConnected);

    public ObservableCollection<HubViewModel> Hubs { get; } = [];
    public ObservableCollection<ProgramViewModel> Programs { get; } = [];
    public ConsoleViewModel Console => _console;
    public TrackLayoutViewModel Track { get; }

    public MainWindowViewModel(
        IProjectRepository projectRepository,
        HubManager hubManager,
        ConsoleViewModel console)
    {
        _projectRepository = projectRepository;
        _hubManager = hubManager;
        _console = console;
        Track = new TrackLayoutViewModel(_project.Sections, _console);

        _hubManager.HubAdded += (_, connection) => Dispatcher.UIThread.Post(() => AddHub(connection));
        _hubManager.HubChanged += (_, connection) => Dispatcher.UIThread.Post(() => UpdateHub(connection));
        _hubManager.ScanningChanged += (_, _) => Dispatcher.UIThread.Post(() => IsScanning = _hubManager.IsScanning);
        _hubManager.Message += (_, message) => _console.WriteLine(message.Text, message.Level switch
        {
            HubMessageLevel.Success => ConsoleEntryLevel.Success,
            HubMessageLevel.Warning => ConsoleEntryLevel.Warning,
            HubMessageLevel.Error => ConsoleEntryLevel.Error,
            _ => ConsoleEntryLevel.Info
        });

        _console.WriteLine("Brick Automation Project initialized", ConsoleEntryLevel.Success);
        _console.WriteLine("Ready to scan for LEGO hubs...");
    }

    [RelayCommand]
    private async Task NewProject()
    {
        await UseProjectAsync(new TrainProjectModel());
        _console.WriteLine("New project created");
    }

    [RelayCommand]
    private async Task SaveProject()
    {
        try
        {
            SyncViewModelsToModel();
            await _projectRepository.SaveAsync(_project, "project.bap");
            _console.WriteLine("Project saved", ConsoleEntryLevel.Success);
        }
        catch (Exception ex)
        {
            _console.WriteLine($"Save failed: {ex.Message}", ConsoleEntryLevel.Error);
        }
    }

    [RelayCommand]
    private async Task LoadProject()
    {
        try
        {
            var project = await _projectRepository.LoadAsync("project.bap");
            if (project == null)
            {
                _console.WriteLine("Could not open project.bap. The current project is unchanged", ConsoleEntryLevel.Error);
                return;
            }
            await UseProjectAsync(project);
            _console.WriteLine("Project loaded", ConsoleEntryLevel.Success);
        }
        catch (Exception ex)
        {
            _console.WriteLine($"Load failed: {ex.Message}", ConsoleEntryLevel.Error);
        }
    }

    [RelayCommand]
    private void AddProgram()
    {
        var program = new TrainProgramModel { Name = $"Program {Programs.Count + 1}" };
        _project.Programs.Add(program);
        Programs.Add(new ProgramViewModel(program));
        _console.WriteLine($"Added program: {program.Name}");
    }

    [RelayCommand]
    private void RemoveProgram(ProgramViewModel? programVm)
    {
        if (programVm == null) return;
        _project.Programs.RemoveAll(p => p.Name == programVm.Name);
        Programs.Remove(programVm);
    }

    [RelayCommand]
    private Task Scan() => _hubManager.IsScanning ? _hubManager.StopScanAsync() : _hubManager.StartScanAsync();

    /// <summary>
    /// Stop every train, switch, program and simulated train, and keep them stopped until Resume.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task StopEverything()
    {
        var stopping = _hubManager.StopEverythingAsync();
        IsStopped = true;
        foreach (var program in Programs)
            program.Stop();
        Track.StopTrains();
        foreach (var hub in Hubs)
        {
            hub.IsMotionAllowed = false;
            hub.UpdateFromModel();
        }

        var missed = await stopping;
        if (missed.Count == 0)
            _console.WriteLine("Everything is stopped. Press Resume to allow movement again", ConsoleEntryLevel.Warning);
        else
            _console.WriteLine(
                $"Could not reach {string.Join(", ", missed.Select(h => h.Hub.Name))}. Stop it by hand. Everything else is stopped",
                ConsoleEntryLevel.Error);
    }

    [RelayCommand]
    private void Resume()
    {
        _hubManager.Resume();
        IsStopped = false;
        foreach (var hub in Hubs)
            hub.IsMotionAllowed = true;
        _console.WriteLine("Movement allowed again. Trains stay still until you start them", ConsoleEntryLevel.Success);
    }

    private void SyncViewModelsToModel()
    {
        _project.RegisteredTrains.Clear();
        foreach (var hub in Hubs)
            _project.RegisteredTrains.Add(hub.Model);
    }

    private async Task UseProjectAsync(TrainProjectModel project)
    {
        foreach (var hub in Hubs)
            hub.Detach();
        Hubs.Clear();
        Programs.Clear();
        _project = project;

        var connections = await _hubManager.UseProjectAsync(project);
        foreach (var hub in project.RegisteredTrains)
            Hubs.Add(NewHub(hub, connections.FirstOrDefault(c => c.Hub == hub)));
        foreach (var program in project.Programs)
            Programs.Add(new ProgramViewModel(program));

        Track.UseSections(project.Sections);
        OnPropertyChanged(nameof(ConnectedHubCount));
    }

    private HubViewModel NewHub(HubModel hub, IHubConnection? connection) =>
        new(hub, _hubManager, connection) { IsMotionAllowed = !_hubManager.IsStopped };

    private void AddHub(IHubConnection connection)
    {
        // The project may have been swapped while this was on its way
        if (!_hubManager.Hubs.Contains(connection)) return;

        var hub = NewHub(connection.Hub, connection);
        Hubs.Add(hub);
        hub.UpdateFromModel();
        OnPropertyChanged(nameof(ConnectedHubCount));
    }

    private void UpdateHub(IHubConnection connection)
    {
        Hubs.FirstOrDefault(h => h.Model == connection.Hub)?.UpdateFromModel();
        OnPropertyChanged(nameof(ConnectedHubCount));
    }
}
