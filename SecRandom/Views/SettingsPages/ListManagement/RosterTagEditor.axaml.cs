using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SecRandom.Core.Services.Profiles;
using static SecRandom.Langs.SettingsPages.ListManagement.RosterTransfer.RosterTransferText;

namespace SecRandom.Views.SettingsPages.ListManagement;

public partial class RosterTagEditor : UserControl
{
    public static string InputHint => Get("C_TagInput");
    public static string AddLabel => Get("C_TagAdd");
    public static string SuggestionsLabel => Get("C_TagSuggestions");

    private readonly List<string> _chosen = [];
    private string[] _available = [];
    private string _original = string.Empty;
    internal event Action? Changed;

    public RosterTagEditor()
    {
        InitializeComponent();
        Input.AddHandler(KeyDownEvent, Input_OnKeyDown, RoutingStrategies.Tunnel);
        Input.TextChanged += (_, _) => UpdateSuggestions();
    }

    internal static RosterTagEditor AppendTo(StackPanel form, IEnumerable<string> roster, string? current)
    {
        var editor = new RosterTagEditor();
        editor.Configure(roster, current);
        form.Children.Add(new TextBlock { Text = Get("C_RosterField_Tags") });
        form.Children.Add(editor);
        return editor;
    }

    internal void Configure(IEnumerable<string> roster, string? current) =>
        Configure(roster.Select(RosterImportParser.SplitTags), current);

    internal void Configure(IEnumerable<IReadOnlyList<string>> roster, string? current)
    {
        _original = current ?? string.Empty;
        _available = roster.SelectMany(tags => tags).GroupBy(tag => tag)
            .OrderByDescending(group => group.Count()).Select(group => group.Key).ToArray();
        SetTags(RosterImportParser.SplitTags(_original));
    }

    // 保存时也接收尚未按回车的文本。只编辑其他字段时保持旧标签的原始格式。
    internal IReadOnlyList<string> Tags => _chosen.Union(Pending).ToArray();
    internal string Value
    {
        get
        {
            var tags = Tags;
            return tags.SequenceEqual(RosterImportParser.SplitTags(_original)) ? _original : string.Join(' ', tags);
        }
    }

    private IReadOnlyList<string> Pending => RosterImportParser.SplitTags(Input.Text ?? string.Empty);

    private void SetTags(IReadOnlyList<string> tags)
    {
        _chosen.Clear();
        _chosen.AddRange(tags);
        Input.Text = string.Empty;
        RefreshChosen();
        SelectionScroll.ScrollToEnd();
    }

    private void RefreshChosen()
    {
        ChosenTags.ItemsSource = _chosen.ToArray();
        SelectionScroll.IsVisible = _chosen.Count != 0;
        UpdateSuggestions();
    }

    private void UpdateSuggestions()
    {
        var pending = Pending;
        AddButton.IsEnabled = pending.Count > 0;
        var (completed, query) = SplitInput(pending);
        var suggestions = _available.Except(_chosen).Except(completed)
            .Where(tag => tag.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(24).ToArray();
        Suggestions.ItemsSource = suggestions;
        SuggestionPanel.IsVisible = suggestions.Length > 0;
        Changed?.Invoke();
    }

    // 点选建议时只补全正在输入的最后一个标签，分隔符之前的内容照常保留。
    private (IEnumerable<string> Completed, string Query) SplitInput(IReadOnlyList<string> pending) =>
        pending.Count > 0 && Input.Text?.EndsWith(pending[^1], StringComparison.Ordinal) == true
            ? (pending.SkipLast(1), pending[^1]) : (pending, string.Empty);

    private void Input_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SetTags(Tags);
    }

    private void AddButton_OnClick(object? sender, RoutedEventArgs e)
    {
        SetTags(Tags);
        Input.Focus();
    }

    private void Suggestion_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string tag }) return;
        var (completed, _) = SplitInput(Pending);
        SetTags(_chosen.Union(completed.Append(tag)).ToArray());
    }

    private void RemoveButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string tag }) return;
        _chosen.Remove(tag);
        RefreshChosen();
    }
}
