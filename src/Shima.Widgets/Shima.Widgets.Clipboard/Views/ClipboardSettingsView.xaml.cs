using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Shima.Widgets.Clipboard.Views;

public partial class ClipboardSettingsView : UserControl
{
    private readonly ClipboardWidgetViewModel _viewModel;
    private bool _isLoading;

    public ClipboardSettingsView(ClipboardWidgetViewModel viewModel)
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
            CaptureImagesCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.CaptureImages);
            PauseClipboardCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.IsPaused);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async void OnCaptureImagesToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        await _viewModel.SetCaptureImagesAsync(CaptureImagesCheck.IsChecked == true).ConfigureAwait(true);
    }

    private async void OnPauseToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        await _viewModel.SetPausedAsync(PauseClipboardCheck.IsChecked == true).ConfigureAwait(true);
    }

    private async void OnClearUnpinnedClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.ClearUnpinnedAsync().ConfigureAwait(true);

    private async void OnResetDefaultsClicked(object sender, RoutedEventArgs e)
    {
        await _viewModel.ResetToDefaultsAsync().ConfigureAwait(true);
        SyncFromViewModel();
    }
}
