using System.Windows;
using AsicFleetManager.ViewModels;

namespace AsicFleetManager;

public partial class PoolsBatchPreviewWindow : Window
{
    public PoolsBatchPreviewWindow(IReadOnlyList<PoolApplyPreviewRow> rows)
    {
        InitializeComponent();
        PreviewGrid.ItemsSource = rows;
        Title = $"Предпросмотр назначения пулов · устройств: {rows.Count}";
    }

    public IReadOnlyCollection<string> IncludedIps =>
        PreviewGrid.Items.OfType<PoolApplyPreviewRow>().Where(row => row.Included).Select(row => row.Ip).ToArray();

    private void ContinueButton_OnClick(object sender, RoutedEventArgs e)
    {
        PreviewGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
        PreviewGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        DialogResult = true;
    }
}
