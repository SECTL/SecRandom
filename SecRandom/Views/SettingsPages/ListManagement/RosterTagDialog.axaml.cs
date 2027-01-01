using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.ComponentModel;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.Logging;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Services.Profiles;
using SecRandom.Shared.Models.Profile;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;
using LR = SecRandom.Langs.SettingsPages.ListManagement.RollCallList.Resources;

namespace SecRandom.Views.SettingsPages.ListManagement;

internal sealed class RosterTagRow : ObservableObject
{
    private bool _selected;
    public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public string Label { get; }
    public string Tags { get; }
    internal IReadOnlyList<string> Values { get; }
    internal object Entry { get; }
    internal Action<string> Write { get; }

    internal RosterTagRow(Student student) : this(student, student.Id, student.Name, student.Group,
        student.Tags, value => student.Tags = value) { }

    internal RosterTagRow(Prize prize) : this(prize, prize.Id, prize.Name, string.Empty,
        prize.Tags, value => prize.Tags = value) { }

    private RosterTagRow(object entry, string id, string name, string group, string tags, Action<string> write)
    {
        Entry = entry;
        var identity = string.Join(" ", new[] { id, name }.Where(text => !string.IsNullOrWhiteSpace(text)));
        Label = string.Join(" | ", new[] { identity, group }.Where(text => !string.IsNullOrWhiteSpace(text)));
        Tags = tags ?? string.Empty;
        Values = RosterImportParser.SplitTags(Tags);
        Write = write;
    }
}

public partial class RosterTagDialog : UserControl
{
    public static string BatchLabel => Get("C_TagBatch");
    public static string RemoveLabel => Get("C_TagRemove");
    public static string SelectLabel => Get("C_TagSelectMatches");
    public static string ClearLabel => Get("C_TagClearSelection");
    public static string NoMatchesLabel => Get("M_TagNoMatches");

    private RosterTagRow[] _rows = [];
    private RosterTagRow[] _matches = [];
    private RosterTagRow? _single;
    private FAContentDialog? _dialog;
    private bool _selecting;

    public RosterTagDialog() => InitializeComponent();

    internal static async Task ShowAsync(Control owner, RosterTagRow[] rows, object? entry,
        Func<bool> stillCurrent, Func<bool> save, ILogger logger)
    {
        if (SettingsView.Current?.IsPreviewMode == true) return;
        if (rows.Length == 0)
        {
            owner.ShowWarningToast(Get("M_TagEmpty"));
            return;
        }

        var single = rows.FirstOrDefault(row => ReferenceEquals(row.Entry, entry));
        if (entry != null && single == null) return;
        var content = new RosterTagDialog();
        var dialog = content.Configure(rows, single);
        if (await dialog.ShowAsync(TopLevel.GetTopLevel(owner)) != FAContentDialogResult.Primary ||
            SettingsView.Current?.IsPreviewMode == true || !stillCurrent()) return;
        try
        {
            if (content.Apply(save)) return;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "保存名单标签失败。");
        }
        owner.ShowWarningToast(Get("M_RuleSaveFailed"));
    }

    internal FAContentDialog Configure(RosterTagRow[] rows, RosterTagRow? single = null)
    {
        _rows = rows;
        _single = single;
        _dialog = new FAContentDialog
        {
            Title = single == null ? BatchLabel : Get("C_TagEdit"),
            Content = this,
            PrimaryButtonText = LR.M_ListNameDialogPrimary_Rename,
            CloseButtonText = LR.C_Cancel
        };
        Operation.IsVisible = Targets.IsVisible = single == null;
        EntryName.IsVisible = single != null;
        EntryName.Text = single?.Label;
        Editor.Configure(rows.Select(row => row.Values), single?.Tags);
        if (single == null)
        {
            SearchBox.PlaceholderText = Get(rows.FirstOrDefault()?.Entry is Prize ? "C_TagInventorySearch" : "C_TagSearch");
            Operation.SelectionChanged += (_, _) => UpdateSelection();
            Editor.Changed += UpdateSelection;
            foreach (var row in rows) row.PropertyChanged += (_, _) => UpdateSelection();
            Filter();
        }
        return _dialog;
    }

    private void SearchBox_OnTextChanged(object? sender, TextChangedEventArgs e) => Filter();

    private void Filter()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        _matches = query.Length == 0 ? _rows : _rows.Where(row =>
            row.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Tags.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        Entries.ItemsSource = _matches;
        RowsScroll.ScrollToHome();
        SelectMatches.IsEnabled = _matches.Length > 0;
        NoMatches.IsVisible = _matches.Length == 0;
        UpdateSelection();
    }

    private void SelectMatches_OnClick(object? sender, RoutedEventArgs e) => Select(_matches, true);
    private void ClearSelection_OnClick(object? sender, RoutedEventArgs e) => Select(_rows, false);

    private void Select(IEnumerable<RosterTagRow> rows, bool selected)
    {
        _selecting = true;
        foreach (var row in rows) row.Selected = selected;
        _selecting = false;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (_selecting || _dialog == null || _single != null) return;
        var count = _rows.Count(row => row.Selected);
        var tags = Editor.Tags;
        var affected = AffectedRows(tags).Count();
        SelectionCount.Text = string.Format(Get("M_TagSelection"), _matches.Length, count, affected);
        ClearSelection.IsEnabled = count > 0;
        _dialog.IsPrimaryButtonEnabled = affected > 0;
    }

    private IEnumerable<RosterTagRow> AffectedRows(IReadOnlyList<string> tags)
    {
        if (tags.Count == 0) return [];
        var remove = Operation.SelectedIndex == 1;
        return _rows.Where(row => row.Selected && (remove
            ? tags.Any(tag => row.Values.Contains(tag))
            : tags.Any(tag => !row.Values.Contains(tag))));
    }

    private IEnumerable<(RosterTagRow Row, string Value)> Changes()
    {
        if (_single != null)
        {
            var value = Editor.Value;
            if (_single.Tags != value) yield return (_single, value);
            yield break;
        }

        var tags = Editor.Tags;
        foreach (var row in AffectedRows(tags))
        {
            var after = Operation.SelectedIndex == 1 ? row.Values.Except(tags) : row.Values.Union(tags);
            yield return (row, string.Join(' ', after));
        }
    }

    internal bool Apply(Func<bool> save)
    {
        var changes = Changes().ToList();
        if (changes.Count == 0) return true;

        // 仅在确认后更新原对象，整批写一次，保存失败时还原每行的原始文本。
        var saved = false;
        try
        {
            foreach (var (row, value) in changes) row.Write(value);
            saved = save();
            return saved;
        }
        finally
        {
            if (!saved)
                foreach (var (row, _) in changes) row.Write(row.Tags);
        }
    }
}
