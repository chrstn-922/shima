using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Shima.Widgets.VolumeMixer.Views;

public partial class VolumeMixerSettingsView : UserControl
{
    private readonly VolumeMixerWidgetViewModel _viewModel;
    private bool _syncing;

    public VolumeMixerSettingsView(VolumeMixerWidgetViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;
        SyncCheckBox();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
        _viewModel.SettingsChanged += OnViewModelSettingsChanged;
        SyncCheckBox();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
    }

    private void OnViewModelSettingsChanged(object? sender, EventArgs e) => SyncCheckBox();

    private void SyncCheckBox()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(SyncCheckBox);
            }

            return;
        }

        _syncing = true;
        try
        {
            ShowSystemSoundsCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.ShowSystemSounds);
        }
        finally
        {
            _syncing = false;
        }
    }

    private async void OnShowSystemSoundsToggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncing)
        {
            return;
        }

        await _viewModel.SetShowSystemSoundsAsync(ShowSystemSoundsCheck.IsChecked == true).ConfigureAwait(true);
    }

    private async void OnResetDefaultsClicked(object sender, RoutedEventArgs e)
    {
        await _viewModel.ResetToDefaultsAsync().ConfigureAwait(true);
        SyncCheckBox();
    }
}
