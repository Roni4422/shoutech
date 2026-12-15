using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Standalone account card window. The card body lives in
/// <see cref="AccCardPanel"/>, shared with the chart-of-accounts
/// window (one-window chart + card, docs/COA_ONE_WINDOW_STUDY.md);
/// this window adds record navigation and its action buttons for
/// callers that open a single account card directly.
/// </summary>
public partial class AccCard : BaseWin, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Cinder";

    public InfoRef? CurrentInfoRef => CardPanel.CurrentInfoRef;

    public InfoContext? CurrentInfoContext => null;

    public event EventHandler? Saved;

    public AccCard() : this(null, null) { }

    public AccCard(string parentCode) : this(null, parentCode) { }

    internal AccCard(AccRepo.AccRec record) : this(record, record.ParentCode) { }

    private AccCard(AccRepo.AccRec? record, string? parentCode)
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        AttachSerialSearch(
            TxtSerial,
            typed => Task.FromResult(FetchTypedAccountNumber(typed)),
            CurrentSerialNumber);
        CardPanel.Saved += (_, _) => Saved?.Invoke(this, EventArgs.Empty);
        CardPanel.RecordChanged += (_, _) =>
        {
            UpdateSerial();
            UpdateNavigationState();
            PublishInfoSelection();
        };
        CardPanel.LoadAccount(record, parentCode);
        CardPanel.SetReadOnlyMode(!string.IsNullOrWhiteSpace(record?.SystemRole));
    }

    // Accounts have no stored numeric serial (identity is a Guid and
    // the account code), so the navigator serial is the record's
    // one-based position in account-code order. A new account shows
    // last position + 1. Typing a position or exact account code
    // fetches that account; this search box is never read on save.
    private string CurrentSerialNumber()
    {
        var rows = AccRepo.LoadAll();
        if (CardPanel.Current is { } current)
        {
            var index = rows.FindIndex(x => x.Id == current.Id);
            if (index >= 0)
                return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        return ResolveNextSerialNumber(
                Enumerable.Range(1, rows.Count).Select(x => (long)x))
            .ToString(CultureInfo.InvariantCulture);
    }

    private void UpdateSerial() => TxtSerial.Text = CurrentSerialNumber();

    private bool ConfirmDiscard()
        => !CardPanel.IsDirty
           || DlgSvc.ConfirmDestructive(
               this, T("RecordNavigation.DiscardChanges"),
               T("RecordNavigation.Title"), "Common.Discard", "Discard");

    private bool LoadAccountAt(int index)
    {
        var rows = AccRepo.LoadAll();
        if (index < 0 || index >= rows.Count) return false;
        if (CardPanel.Current?.Id == rows[index].Id)
        {
            UpdateSerial();
            UpdateNavigationState();
            return true;
        }
        if (!ConfirmDiscard())
        {
            UpdateSerial();
            return false;
        }
        CardPanel.LoadAccount(rows[index]);
        return CardPanel.Current?.Id == rows[index].Id;
    }

    private bool FetchTypedAccountNumber(string typed)
    {
        try
        {
            var rows = AccRepo.LoadAll();
            var index = -1;
            if (int.TryParse(typed, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var number)
                && number >= 1 && number <= rows.Count)
                index = number - 1;
            if (index < 0)
                index = rows.FindIndex(x => string.Equals(
                    LangDirSv.WesternDigits(x.Code), typed,
                    StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"No account record carries number {typed}."),
                    "AccCard.FetchTypedAccountNumber");
                DlgSvc.Warning(this, T("RecordNavigation.NotFound"), T("RecordNavigation.Title"));
                return false;
            }
            return LoadAccountAt(index);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "AccCard.FetchTypedAccountNumber");
            return false;
        }
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        CardPanel.NewAccount(null);
    }

    private void First_Click(object sender, RoutedEventArgs e) => NavigateTo(int.MinValue);
    private void Previous_Click(object sender, RoutedEventArgs e) => NavigateTo(-1);
    private void PreviousTen_Click(object sender, RoutedEventArgs e) => NavigateTo(-10);
    private void Next_Click(object sender, RoutedEventArgs e) => NavigateTo(1);
    private void NextTen_Click(object sender, RoutedEventArgs e) => NavigateTo(10);
    private void Last_Click(object sender, RoutedEventArgs e) => NavigateTo(int.MaxValue);

    private void NavigateTo(int offset)
    {
        var rows = AccRepo.LoadAll();
        if (rows.Count == 0) return;
        var index = CardPanel.Current is null
            ? rows.Count
            : rows.FindIndex(x => x.Id == CardPanel.Current.Id);
        if (index < 0) index = rows.Count;
        LoadAccountAt(ResolveSerialNavigationTarget(index, rows.Count, offset));
    }

    private void UpdateNavigationState()
    {
        var rows = AccRepo.LoadAll();
        var index = CardPanel.Current is null
            ? rows.Count
            : rows.FindIndex(x => x.Id == CardPanel.Current.Id);
        if (index < 0) index = rows.Count;
        var hasRecords = rows.Count > 0;
        var canPrevious = hasRecords && index > 0;
        var canNext = hasRecords && index < rows.Count - 1;
        BtnFirst.IsEnabled = hasRecords && (CardPanel.Current is null || index > 0);
        BtnPrevious.IsEnabled = canPrevious;
        BtnPreviousTen.IsEnabled = canPrevious;
        BtnNext.IsEnabled = canNext;
        BtnNextTen.IsEnabled = canNext;
        BtnLast.IsEnabled = hasRecords && (CardPanel.Current is null || index < rows.Count - 1);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // Preserve the standalone card's flow: after a successful save
        // the card is ready for the next account.
        if (CardPanel.Save())
            CardPanel.NewAccount(null);
    }

    private void FinancialClassification_Click(object sender, RoutedEventArgs e)
    {
        if (CardPanel.Current is not { } account)
        {
            MessageBox.Show(this, T("FinStmt.SelectAccount"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new FinStmtWin(account) { Owner = this };
        window.ShowDialog();
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => CardPanel.BeginEdit();

    private void Disable_Click(object sender, RoutedEventArgs e) => CardPanel.Disable();

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (CardPanel.Delete())
            Close();
    }

    private void Statement_Click(object sender, RoutedEventArgs e) => RptNav.OpenAccountStatement(this);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void ApplyLocalizedText()
    {
        try { UiLoczr.ApplyToWindow(this); }
        catch (Exception exLoc)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exLoc, "AccCard.ApplyLocalizedText");
        }
        CardPanel.ApplyLanguage();
    }
}
