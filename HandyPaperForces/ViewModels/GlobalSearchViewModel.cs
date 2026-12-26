using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using HandyPaperForces.Data;
using HandyPaperForces.Models;
using HandyPaperForces.Services;
using HandyPaperForces.Views;

namespace HandyPaperForces.ViewModels;

public class GlobalSearchViewModel : ViewModelBase
{
    private string _searchText = "";
    public string SearchText { get => _searchText; set => Set(ref _searchText, value); }

    private bool _hasSearched;
    public string StatusText => !_hasSearched ? "" : Results.Count == 1 ? "1 matching record" : $"{Results.Count} matching records";
    public bool ShowEmptyState => _hasSearched && Results.Count == 0;

    public ObservableCollection<SearchResultRow> Results { get; } = new();

    public RelayCommand SearchCommand { get; }

    public GlobalSearchViewModel()
    {
        SearchCommand = new RelayCommand(Search, () => !string.IsNullOrWhiteSpace(SearchText));
    }

    /// <summary>Maps a searched record to the PageAccess key required to view or open it.</summary>
    public static string? RequiredPageFor(object record) => record switch
    {
        Client => "clients",
        Vendor => "vendors",
        Document d => d.Type == DocType.Invoice ? "invoices" : "estimates",
        WorkOrder => "workorders",
        Project => "projects",
        PurchaseOrder => "purchaseorders",
        Rfq => "rfqs",
        Rfi => "rfis",
        Part => "parts",
        HousePart => "houseparts",
        Employee => "employees",
        Expense => "expenses",
        _ => null,
    };

    private static void OpenModal(Window w)
    {
        w.Owner = Application.Current?.MainWindow;
        w.ShowDialog();
    }

    public void Search()
    {
        Results.Clear();
        if (!PageAccess.CanOpen("search")) return;
        foreach (var h in SearchService.Find(SearchText))
        {
            var hit = h;
            var requiredPage = RequiredPageFor(hit.Record);
            if (requiredPage != null && !PageAccess.CanOpen(requiredPage)) continue;

            Action open = hit.Record switch
            {
                Client c => () => { if (PageAccess.Require("clients")) OpenModal(new ClientEditWindow(c)); },
                Vendor v => () => { if (PageAccess.Require("vendors")) OpenModal(new VendorEditWindow(v)); },
                Document d => () => { var key = d.Type == DocType.Invoice ? "invoices" : "estimates"; if (PageAccess.Require(key)) OpenModal(new DocumentEditWindow(d.Type, d.Id)); },
                WorkOrder w => () => { if (PageAccess.Require("workorders")) OpenModal(new WorkOrderEditWindow(w.Id, null)); },
                Project p => () => { if (PageAccess.Require("projects")) OpenModal(new ProjectEditWindow(p.Id)); },
                PurchaseOrder o => () => { if (PageAccess.Require("purchaseorders")) OpenModal(new PurchaseOrderEditWindow(o.Id)); },
                Rfq q => () => { if (PageAccess.Require("rfqs")) OpenModal(new RfqEditWindow(q.Id)); },
                Rfi r => () => { if (PageAccess.Require("rfis")) OpenModal(new RfiEditWindow(r)); },
                Part pt => () => { if (PageAccess.Require("parts")) OpenModal(new PartEditWindow(pt.Id)); },
                HousePart hp => () => { if (PageAccess.Require("houseparts")) OpenModal(new HousePartEditWindow(hp.Id)); },
                Employee e => () => { if (PageAccess.Require("employees")) OpenModal(new EmployeeEditWindow(e)); },
                Expense x => () => { if (PageAccess.Require("expenses")) OpenModal(new ExpenseEditWindow(x)); },
                _ => () => { },
            };
            Results.Add(new SearchResultRow { TypeLabel = hit.Kind, Title = hit.Title, Detail = hit.Detail, OpenAction = open });
        }
        _hasSearched = true;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ShowEmptyState));
    }
}
