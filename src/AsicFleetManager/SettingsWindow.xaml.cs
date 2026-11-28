using System.Windows;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _viewModel;

    public SettingsWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        MinerPasswordBox.Password = viewModel.Password;
    }

    private void MinerPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e) =>
        _viewModel.SetPassword(MinerPasswordBox.Password);
}
