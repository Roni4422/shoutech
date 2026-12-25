using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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

    private bool _syncingDirectory;

    // CA1861: constant separator array allocated once, not per call.
    private static readonly char[] SearchSeparators = { ' ', '\t' };

    /// <summary>One chart-of-accounts directory row beside the card.</summary>
    internal sealed class DirItem
    {
        public required AccRepo.AccRec Rec { get; init; }
        public string Code => Rec.Code;
        public string Name => Rec.Name;
        public string Display => Rec.Code + "  " + Rec.Name;
        public Thickness Indent { get; init; }
    }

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
        CardPanel.Saved += (_, _) =>
        {
            Saved?.Invoke(this, EventArgs.Empty);
            RefreshDirectory();
        };
        CardPanel.Deleted += (_, _) => RefreshDirectory();
        CardPanel.RecordChanged += (_, _) =>
        {
            UpdateSerial();
            UpdateNavigationState();
            UpdateEditSaveButton();
            SelectCurrentInDirectory();
            PublishInfoSelection();
        };
        CardPanel.LoadAccount(record, parentCode);
        RefreshDirectory();
        UpdateEditSaveButton();
    }

    // ---- Chart-of-accounts directory beside the card (Man) ----
    // Column 0 is the start side: right in Arabic, left in English.
    // Clicking an account loads its data into the card; the search
    // box matches text from several parts in any order.
    private void RefreshDirectory()
    {
        try
        {
            var rows = AccRepo.LoadAll();
            var byCode = rows
                .GroupBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            int Depth(AccRepo.AccRec rec)
            {
                var depth = 0;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var parent = rec.ParentCode;
                while (!string.IsNullOrWhiteSpace(parent)
                       && seen.Add(parent)
                       && byCode.TryGetValue(parent, out var up))
                {
                    depth++;
                    parent = up.ParentCode;
                }
                return depth;
            }
            var tokens = LangDirSv.WesternDigits(TxtDirSearch.Text ?? "")
                .Split(SearchSeparators, StringSplitOptions.RemoveEmptyEntries);
            var items = rows
                .Where(x => tokens.All(t =>
                    LangDirSv.WesternDigits(x.Code + " " + x.Name + " " + x.NameEn)
                        .Contains(t, StringComparison.OrdinalIgnoreCase)))
                .Select(x => new DirItem
                {
                    Rec = x,
                    Indent = new Thickness(Depth(x) * 14, 2, 2, 2),
                })
                .ToList();
            _syncingDirectory = true;
            try
            {
                LstAccounts.ItemsSource = items;
                SelectCurrentInDirectory();
            }
            finally { _syncingDirectory = false; }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AccCard.RefreshDirectory");
        }
    }

    private void SelectCurrentInDirectory()
    {
        if (LstAccounts.ItemsSource is not IEnumerable<DirItem> items) return;
        var current = CardPanel.Current;
        var match = current is null
            ? null
            : items.FirstOrDefault(x => x.Rec.Id == current.Id);
        var wasSyncing = _syncingDirectory;
        _syncingDirectory = true;
        try
        {
            LstAccounts.SelectedItem = match;
            if (match is not null) LstAccounts.ScrollIntoView(match);
        }
        finally { _syncingDirectory = wasSyncing; }
    }

    private void TxtDirSearch_TextChanged(object sender, TextChangedEventArgs e)
        => RefreshDirectory();

    private void LstAccounts_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingDirectory) return;
        if (LstAccounts.SelectedItem is not DirItem item) return;
        if (CardPanel.Current?.Id == item.Rec.Id) return;
        if (!ConfirmDiscard())
        {
            SelectCurrentInDirectory();
            return;
        }
        CardPanel.LoadAccount(item.Rec);
    }

    private void UpdateEditSaveButton()
    {
        // Five card buttons only (New/Edit/Delete/Cancel/Close):
        // Edit becomes Save while the card is being edited or is new.
        var saving = CardPanel.IsEditing || CardPanel.IsNew;
        BtnEditSave.Content = T(saving ? "Common.Save" : "Common.Edit");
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
        CardPanel.NewAccount(
            (LstAccounts.SelectedItem as DirItem)?.Rec.Code);
        UpdateEditSaveButton();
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

    private void EditSave_Click(object sender, RoutedEventArgs e)
    {
        if (CardPanel.IsEditing || CardPanel.IsNew)
        {
            if (CardPanel.Save())
                RefreshDirectory();
        }
        else
        {
            CardPanel.BeginEdit();
        }
        UpdateEditSaveButton();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        // Cancel discards unsaved edits and shows the stored account
        // again (a new unsaved account clears to a fresh card).
        if (!ConfirmDiscard()) return;
        var current = CardPanel.Current;
        if (current is null)
            CardPanel.NewAccount(null);
        else
            CardPanel.LoadAccount(
                AccRepo.LoadAll().FirstOrDefault(x => x.Id == current.Id) ?? current);
        UpdateEditSaveButton();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!CardPanel.Delete()) return;
        RefreshDirectory();
        var first = (LstAccounts.ItemsSource as IEnumerable<DirItem>)?.FirstOrDefault();
        if (first is not null)
            CardPanel.LoadAccount(first.Rec);
        else
            CardPanel.NewAccount(null);
        UpdateEditSaveButton();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void ApplyLocalizedText()
    {
        try { UiLoczr.ApplyToWindow(this); }
        catch (Exception exLoc)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exLoc, "AccCard.ApplyLocalizedText");
        }
        CardPanel.ApplyLanguage();
        UpdateEditSaveButton();
    }
}
