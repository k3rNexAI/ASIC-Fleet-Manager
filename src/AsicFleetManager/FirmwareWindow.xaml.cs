using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using AsicFleetManager.Core.Domain;
using AsicFleetManager.Core.Services;

namespace AsicFleetManager;

public sealed class FirmwareDeviceRow(MinerSnapshot snapshot)
{
    public MinerSnapshot Snapshot { get; } = snapshot;
    public string Ip => Snapshot.Host;
    public string Model => Snapshot.Model;
    public string Firmware => Snapshot.FirmwareVersion;
    public string Platform => Snapshot.Platform;
    public string ControlBoard => Snapshot.ControlBoardSocFamily;
    public string Status { get; set; } = "Ожидает выбора пакета";
    public bool Compatible { get; set; }
}

public partial class FirmwareWindow : Window
{
    private readonly BraiinsFirmwareFeedClient _feed = new();
    private readonly BraiinsRestApiClient _api = new();
    private readonly MinerCredentials _credentials;
    private readonly ObservableCollection<FirmwareDeviceRow> _devices;
    private IReadOnlyList<BraiinsFirmwareArtifact> _artifacts = [];
    private bool _busy;

    public FirmwareWindow(IEnumerable<MinerSnapshot> snapshots, MinerCredentials credentials)
    {
        InitializeComponent();
        _credentials = credentials;
        _devices = new ObservableCollection<FirmwareDeviceRow>(snapshots
            .Where(snapshot => snapshot.Error is null)
            .OrderBy(snapshot => snapshot.Address.ToString(), StringComparer.Ordinal)
            .Select(snapshot => new FirmwareDeviceRow(snapshot)));
        DeviceGrid.ItemsSource = _devices;
        Loaded += async (_, _) => await LoadReleasesAsync();
    }

    private async Task LoadReleasesAsync()
    {
        try
        {
            RefreshButton.IsEnabled = false;
            ProgressText.Text = "Загрузка feed…";
            var releases = await _feed.GetReleasesAsync(CancellationToken.None);
            ReleaseCombo.ItemsSource = releases;
            if (releases.Count > 0) ReleaseCombo.SelectedIndex = 0;
            else ProgressText.Text = "В feed нет распознанных версий.";
        }
        catch (Exception error)
        {
            ProgressText.Text = "Feed недоступен";
            MessageBox.Show(this, $"Не удалось прочитать официальный feed: {error.Message}", "Firmware feed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { RefreshButton.IsEnabled = !_busy; }
    }

    private async void ReleaseCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReleaseCombo.SelectedItem is not BraiinsFirmwareRelease release || _busy) return;
        try
        {
            ArtifactCombo.ItemsSource = null;
            ProgressText.Text = "Поиск system-upgrade пакетов…";
            _artifacts = await _feed.GetSystemUpgradeArchivesAsync(release.Version, CancellationToken.None);
            ArtifactCombo.ItemsSource = _artifacts;
            if (_artifacts.Count > 0) ArtifactCombo.SelectedIndex = 0;
            UpdateCompatibility();
            ProgressText.Text = _artifacts.Count == 0 ? "Нет поддерживаемых REST-пакетов в релизе" : $"Найдено system-upgrade пакетов: {_artifacts.Count}";
        }
        catch (Exception error)
        {
            _artifacts = [];
            ProgressText.Text = "Ошибка каталога";
            MessageBox.Show(this, $"Не удалось прочитать релиз: {error.Message}", "Firmware feed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdateCompatibility()
    {
        var artifact = ArtifactCombo.SelectedItem as BraiinsFirmwareArtifact;
        foreach (var row in _devices)
        {
            row.Compatible = artifact is not null && BraiinsFirmwareCompatibility.IsCompatible(
                new BraiinsFirmwareIdentity(row.Platform, row.ControlBoard), artifact.Platform);
            row.Status = artifact is null ? "Нет пакета" : row.Compatible
                ? "Совместимость по platform + control board подтверждена"
                : "Заблокировано: неизвестная/несовпадающая плата";
        }
        DeviceGrid.Items.Refresh();
        DeviceGrid.SelectedItems.Clear();
        foreach (var row in _devices.Where(device => device.Compatible)) DeviceGrid.SelectedItems.Add(row);
    }

    private void ArtifactCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCompatibility();

    private async void RefreshButton_OnClick(object sender, RoutedEventArgs e) => await LoadReleasesAsync();

    private async void UpgradeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_busy || ArtifactCombo.SelectedItem is not BraiinsFirmwareArtifact artifact)
        {
            MessageBox.Show(this, "Выберите релиз и поддерживаемый system-upgrade пакет.", "Firmware", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var selected = DeviceGrid.SelectedItems.OfType<FirmwareDeviceRow>().ToArray();
        if (selected.Length == 0 || selected.Any(row => !row.Compatible))
        {
            MessageBox.Show(this, "Выберите хотя бы один совместимый ASIC. Несовместимые и неизвестные платы будут заблокированы.", "Firmware", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var settingsChoice = DiscardSettingsCheckBox.IsChecked == true
            ? "После обновления настройки будут сброшены."
            : "Настройки будут сохранены (discard_settings=false).";
        var bbbNandWarning = selected.Any(row => row.Platform == "AM3_BBB")
            ? "\n\nBBB/NAND: приложение не определяет загрузку с NAND или SD. Продолжайте только если каждый выбранный BBB работает с NAND; для SD-boot используйте Braiins Toolbox."
            : "";
        var confirm = MessageBox.Show(this,
            $"Будет загружен официальный пакет BOS {artifact.Version} для {artifact.Platform}, проверен ({artifact.VerificationDescription}) и последовательно отправлен на {selected.Length} ASIC.{bbbNandWarning}\n\n{settingsChoice}\n\nОперация предназначена только для уже работающей Braiins OS. ASIC может стать недоступным; приложение не проверяет завершение обновления и не повторяет запросы. Продолжить?",
            "Подтверждение экспериментального обновления", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            ProgressBar.Value = 0;
            ProgressText.Text = "Загрузка и проверка пакета…";
            var progress = new Progress<double>(value => ProgressBar.Value = value);
            var archive = await _feed.DownloadAndVerifyAsync(artifact, progress, CancellationToken.None);
            ProgressText.Text = $"Проверка пройдена · {artifact.VerificationDescription} · {archive.Length:N0} байт";
            for (var index = 0; index < selected.Length; index++)
            {
                var row = selected[index];
                if (!row.Compatible || row.Snapshot.Platform is "UNKNOWN" || row.Snapshot.ControlBoardSocFamily is "UNKNOWN")
                {
                    row.Status = "Заблокировано: hardware identity неизвестна";
                    continue;
                }
                row.Status = "Отправка…";
                DeviceGrid.Items.Refresh();
                try
                {
                    var result = await _api.UpgradeSystemAsync(row.Snapshot.Address, _credentials, archive,
                        DiscardSettingsCheckBox.IsChecked == true, CancellationToken.None);
                    row.Status = result.Message;
                }
                catch (Exception error)
                {
                    // A timeout after POST is ambiguous. We deliberately do not retry.
                    row.Status = $"Результат неопределён; запрос мог выполниться ({error.GetType().Name}). Повтор не выполнялся.";
                }
                ProgressBar.Value = (index + 1d) * 100 / selected.Length;
                ProgressText.Text = $"Завершена отправка {index + 1}/{selected.Length}; ожидание завершения прошивки не выполняется";
                DeviceGrid.Items.Refresh();
            }
        }
        catch (Exception error)
        {
            ProgressText.Text = "Проверка не пройдена — отправки не было";
            MessageBox.Show(this, $"Пакет не будет отправлен, пока все проверки не пройдут.\n\n{error.Message}", "Firmware verification failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        UpgradeButton.IsEnabled = !value;
        RefreshButton.IsEnabled = !value;
        ReleaseCombo.IsEnabled = !value;
        ArtifactCombo.IsEnabled = !value;
        DiscardSettingsCheckBox.IsEnabled = !value;
    }
}
