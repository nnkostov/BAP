using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using BAP.Ble;
using BAP.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace BAP.Desktop.Views;

public partial class MainWindow : Window
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(4);
    private bool _hubsReleased;

    public MainWindow()
    {
        InitializeComponent();
        // Tunnel, so Space reaches us before a focused button or slider takes it
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || FocusManager?.GetFocusedElement() is TextBox) return;
        (DataContext as MainWindowViewModel)?.StopEverythingCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>
    /// Stop the trains and let go of the hubs before the app goes away.
    /// </summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_hubsReleased || App.Services?.GetService<HubManager>() is not { } hubs) return;

        e.Cancel = true;
        IsEnabled = false;
        await Task.WhenAny(hubs.DisposeAsync().AsTask(), Task.Delay(ShutdownTimeout));
        _hubsReleased = true;
        Close();
    }
}
