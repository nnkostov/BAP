using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;
using BAP.Desktop.ViewModels;

namespace BAP.Desktop.Views;

public partial class ConsoleView : UserControl
{
    private ConsoleViewModel? _console;

    public ConsoleView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_console != null) _console.Entries.CollectionChanged -= OnEntriesChanged;
        _console = DataContext as ConsoleViewModel;
        if (_console != null) _console.Entries.CollectionChanged += OnEntriesChanged;
    }

    // Keep the newest line in view, so a lost hub doesn't go unnoticed
    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            Dispatcher.UIThread.Post(() => Log.ScrollIntoView(Log.ItemCount - 1), DispatcherPriority.Background);
    }
}
