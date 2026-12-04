using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Shima.Widgets.Inbox.Views;

public partial class InboxSettingsView : UserControl
{
    private readonly InboxWidgetViewModel _viewModel;
    private bool _isLoading;

    public InboxSettingsView(InboxWidgetViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        DataContext = _viewModel;

        InitializeComponent();
        SyncControlsFromViewModel();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
        _viewModel.SettingsChanged += OnViewModelSettingsChanged;
        SyncControlsFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
    }

    private void OnViewModelSettingsChanged(object? sender, EventArgs e) => SyncControlsFromViewModel();

    private void SyncControlsFromViewModel()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(SyncControlsFromViewModel);
            }

            return;
        }

        _isLoading = true;
        try
        {
            MaskBodyCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.MaskNotificationBodyInPopups);
            PreviewDurationBox.Text = _viewModel.PreviewDurationSeconds.ToString(CultureInfo.InvariantCulture);
            ExcludedAppsBox.Text = _viewModel.ExcludedAppsInputText;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void OnOpenWindowsSettingsClicked(object sender, RoutedEventArgs e) =>
        _viewModel.OpenWindowsNotificationSettings();

    private async void OnRequestAccessClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.RequestNotificationAccessAsync().ConfigureAwait(true);

    private async void OnMaskBodyToggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        await _viewModel.SetMaskNotificationBodyAsync(MaskBodyCheck.IsChecked == true).ConfigureAwait(true);
    }

    private async void OnPreviewDurationLostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoading)
        {
            return;
        }

        if (int.TryParse(PreviewDurationBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            await _viewModel.SetPreviewDurationSecondsAsync(seconds).ConfigureAwait(true);
        }

        PreviewDurationBox.Text = _viewModel.PreviewDurationSeconds.ToString(CultureInfo.InvariantCulture);
    }

    private async void OnSaveExclusionsClicked(object sender, RoutedEventArgs e) =>
        await _viewModel.SetExcludedAppsFromTextAsync(ExcludedAppsBox.Text).ConfigureAwait(true);

    private async void OnResetDefaultsClicked(object sender, RoutedEventArgs e)
    {
        await _viewModel.ResetToDefaultsAsync().ConfigureAwait(true);
        _isLoading = true;
        SyncControlsFromViewModel();
        _isLoading = false;
    }
}
