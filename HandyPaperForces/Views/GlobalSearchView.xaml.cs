using System.Windows.Controls;
using System.Windows.Input;
using HandyPaperForces.ViewModels;

namespace HandyPaperForces.Views;

public partial class GlobalSearchView : UserControl
{
    private readonly GlobalSearchViewModel _vm;

    public GlobalSearchView()
    {
        InitializeComponent();
        _vm = new GlobalSearchViewModel();
        DataContext = _vm;
        SearchBox.Focus();
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _vm.Search();
    }

    private void ResultsGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ResultsGrid.SelectedItem is SearchResultRow row) row.OpenCommand.Execute(null);
    }

    private void ResultsGrid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ResultsGrid.SelectedItem is SearchResultRow row)
        {
            e.Handled = true;
            row.OpenCommand.Execute(null);
        }
    }
}
