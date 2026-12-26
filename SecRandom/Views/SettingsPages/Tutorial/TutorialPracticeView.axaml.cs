using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LR = SecRandom.Langs.SettingsPages.Tutorial.Resources;

namespace SecRandom.Views.SettingsPages.Tutorial;

/// <summary>每次打开对话框都从示例数据开始，不接入正式名单、抽取服务或持久化存储。</summary>
public partial class TutorialPracticeView : UserControl
{
    private sealed class PracticeRound(string[] items)
    {
        public string[] Items { get; } = items;
        public List<string> Remaining { get; } = [.. items];
        public Queue<string> Recent { get; } = new();
        public string? Result { get; set; }
    }

    private readonly PracticeRound[] _rounds =
    [
        new([LR.C_Name1, LR.C_Name2, LR.C_Name3, LR.C_Name4]),
        new([LR.C_Prize1, LR.C_Prize2, LR.C_Prize3, LR.C_Prize4]),
        new(Enumerable.Range(1, 6).Select(number => number.ToString()).ToArray())
    ];

    private bool _rosterImported;
    private PracticeRound Current => _rounds[ModePicker.SelectedIndex];

    public TutorialPracticeView()
    {
        InitializeComponent();
        var names = _rounds[0].Items;
        SampleIds.Text = string.Join("\n", Enumerable.Range(1, names.Length).Select(id => id.ToString("D2")));
        SampleNames.Text = string.Join("\n", names);
        ModePicker.SelectedIndex = 0;
        ModePicker.SelectionChanged += (_, _) => Refresh();
        ColumnPicker.SelectionChanged += (_, _) => MappingHint.IsVisible = false;
        Refresh();
    }

    private void Import_OnClick(object? sender, RoutedEventArgs e)
    {
        if (ColumnPicker.SelectedIndex != 1)
        {
            MappingHint.IsVisible = true;
            return;
        }

        _rosterImported = true;
        Refresh();
    }

    private void Draw_OnClick(object? sender, RoutedEventArgs e)
    {
        var round = Current;
        if (round.Remaining.Count == 0) return;
        var index = Random.Shared.Next(round.Remaining.Count);
        round.Result = round.Remaining[index];
        round.Remaining.RemoveAt(index);
        round.Recent.Enqueue(round.Result);
        if (round.Recent.Count > 6) round.Recent.Dequeue();
        Refresh();
    }

    private void Reset_OnClick(object? sender, RoutedEventArgs e)
    {
        var round = Current;
        round.Remaining.Clear();
        round.Remaining.AddRange(round.Items);
        round.Result = null;
        Refresh();
    }

    private void Refresh()
    {
        if (ModePicker.SelectedIndex < 0) return;
        MappingPanel.IsVisible = ModePicker.SelectedIndex == 0 && !_rosterImported;
        DrawPanel.IsVisible = !MappingPanel.IsVisible;
        if (!DrawPanel.IsVisible) return;

        var round = Current;
        DrawButton.IsEnabled = round.Remaining.Count > 0;
        ResetButton.IsEnabled = round.Remaining.Count < round.Items.Length;
        RemainingLabel.Text = string.Format(LR.C_Remaining, round.Remaining.Count, round.Items.Length);
        Candidates.Text = round.Remaining.Count == 0 ? LR.C_Exhausted : string.Join("  ·  ", round.Remaining);
        Result.Text = round.Result ?? LR.C_Ready;
        History.Text = round.Recent.Count == 0 ? LR.C_NoHistory : string.Join("  →  ", round.Recent);
    }
}
