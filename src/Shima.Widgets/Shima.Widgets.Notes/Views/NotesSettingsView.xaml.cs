using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Shima.Widgets.Notes.Views;

public partial class NotesSettingsView : UserControl
{
    private readonly NotesWidgetViewModel _viewModel;
    private bool _isLoading;

    public NotesSettingsView(NotesWidgetViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        _isLoading = true;
        InitializeComponent();
        _isLoading = false;
        SyncFromViewModel();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
        _viewModel.SettingsChanged += OnViewModelSettingsChanged;
        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
    }

    private void OnViewModelSettingsChanged(object? sender, EventArgs e) => SyncFromViewModel();

    private void SyncFromViewModel()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(SyncFromViewModel);
            }

            return;
        }

        _isLoading = true;
        try
        {
            ShowWordCountCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.ShowWordCount);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async void OnOptionToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        await _viewModel.SetShowWordCountAsync(ShowWordCountCheck.IsChecked == true).ConfigureAwait(true);
    }

    private async void OnResetDefaultsClicked(object sender, RoutedEventArgs e)
    {
        await _viewModel.ResetToDefaultsAsync().ConfigureAwait(true);
        SyncFromViewModel();
    }
}
