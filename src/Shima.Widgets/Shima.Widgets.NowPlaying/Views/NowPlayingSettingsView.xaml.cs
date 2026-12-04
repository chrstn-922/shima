using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Shima.Widgets.NowPlaying.Views;

public partial class NowPlayingSettingsView : UserControl
{
    private readonly NowPlayingWidgetViewModel _viewModel;
    private bool _syncing;

    public NowPlayingSettingsView(NowPlayingWidgetViewModel viewModel)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        InitializeComponent();
        DataContext = _viewModel;
        SyncCheckBoxes();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
        _viewModel.SettingsChanged += OnViewModelSettingsChanged;
        SyncCheckBoxes();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _viewModel.SettingsChanged -= OnViewModelSettingsChanged;
    }

    private void OnViewModelSettingsChanged(object? sender, EventArgs e) => SyncCheckBoxes();

    private void SyncCheckBoxes()
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(SyncCheckBoxes);
            }

            return;
        }

        _syncing = true;
        try
        {
            ShowCompactPillCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.ShowCompactActivePill);
            ShowCompactArtCheck.SetCurrentValue(ToggleButton.IsCheckedProperty, _viewModel.ShowAlbumArtInCompactPill);
        }
        finally
        {
            _syncing = false;
        }
    }

    private async void OnOptionToggled(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _syncing)
        {
            return;
        }

        if (ReferenceEquals(sender, ShowCompactPillCheck))
        {
            await _viewModel.SetShowCompactActivePillAsync(ShowCompactPillCheck.IsChecked == true).ConfigureAwait(true);
        }
        else if (ReferenceEquals(sender, ShowCompactArtCheck))
        {
            await _viewModel.SetShowAlbumArtInCompactPillAsync(ShowCompactArtCheck.IsChecked == true).ConfigureAwait(true);
        }
    }

    private async void OnResetDefaultsClicked(object sender, RoutedEventArgs e)
    {
        await _viewModel.ResetToDefaultsAsync().ConfigureAwait(true);
        SyncCheckBoxes();
    }
}
