using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Enums.Guide;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Icons;
using SecRandom.Services.Desktop;
using SecRandom.Services.Guide;
using LR = SecRandom.Langs.SettingsPages.Tutorial.Resources;

namespace SecRandom.Views.SettingsPages.Tutorial;

[PageInfo(PageId, FluentIcons.BookFilled, location: PageLocation.Bottom)]
public partial class TutorialSettingsPage : UserControl
{
    public const string PageId = "settings.tutorial";

    private const string DocsUrl = "https://secrandom.sectl.cn/doc/overview.html";

    private readonly GuideService _guide = IAppHost.GetService<GuideService>();
    private readonly List<LessonRow> _rows = [];
    private GuideService.Lesson? _recommendation;

    private sealed record LessonRow(GuideService.Lesson Lesson, FASettingsExpander Card, Button Play, TextBlock? Group);

    public TutorialSettingsPage()
    {
        InitializeComponent();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        _guide.GuideStateChanged += GuideOnStateChanged;
        RefreshCatalog();
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e) => _guide.GuideStateChanged -= GuideOnStateChanged;

    private void GuideOnStateChanged(object? sender, EventArgs e) => RefreshCatalog();

    private void RefreshCatalog()
    {
        DisplayModeComboBox.SelectedIndex = (int)_guide.DisplayMode;
        SnoozeCard.IsVisible = _guide.SnoozedToday;
        foreach (var button in TaskButtons.Children.OfType<Button>())
            button.IsVisible = button.Tag is string route && _guide.CanStartRoute(route);
        TaskSection.IsVisible = TaskButtons.Children.Any(child => child.IsVisible);

        // 引导每切换一句都会通知目录，不能因此重建整页、打断搜索和键盘焦点。
        var lessons = _guide.GetLessons();
        if (!_lessons.SequenceEqual(lessons))
        {
            _lessons = lessons;
            BuildRows(lessons);
        }

        var completed = 0;
        GuideService.Lesson? resume = null;
        GuideService.Lesson? next = null;
        foreach (var row in _rows)
        {
            var lesson = row.Lesson;
            var status = _guide.GetLessonStatus(lesson.Path);
            if (status == "completed") completed++;
            if (status == "inProgress") resume ??= lesson;
            if (status == "new") next ??= lesson;
            var (label, action) = status switch
            {
                "completed" => (LR.C_Completed, LR.C_Replay),
                "inProgress" => (LR.C_InProgress, LR.C_Resume),
                "skipped" => (LR.C_Skipped, LR.C_Play),
                _ => (LR.C_New, LR.C_Play)
            };
            if (Equals(row.Play.Tag, status)) continue;
            row.Play.Tag = status;
            row.Card.Header = $"{lesson.Title}  ·  {label}";
            row.Play.Content = action;
            AutomationProperties.SetName(row.Play, $"{action} · {lesson.Title} · {label}");
        }

        ProgressLabel.Text = string.Format(LR.C_Progress, completed, lessons.Count);
        LessonProgress.Maximum = Math.Max(1, lessons.Count);
        LessonProgress.Value = completed;
        AutomationProperties.SetName(LessonProgress, ProgressLabel.Text);
        _recommendation = resume ?? next;
        Recommendation.IsVisible = _recommendation is not null;
        if (_recommendation is not null)
        {
            Recommendation.Header = string.Format(resume is null ? LR.C_Recommended : LR.C_ContinueWith, _recommendation.Title);
            Recommendation.Description = _recommendation.Description;
            RecommendationButton.Content = resume is null ? LR.C_Play : LR.C_Resume;
            AutomationProperties.SetName(RecommendationButton, $"{RecommendationButton.Content} · {_recommendation.Title}");
        }
        FilterLessons();
    }

    private IReadOnlyList<GuideService.Lesson> _lessons = [];

    private void BuildRows(IReadOnlyList<GuideService.Lesson> lessons)
    {
        _rows.Clear();
        AppLessons.Children.Clear();
        SettingsLessons.Children.Clear();
        foreach (var lesson in lessons.Where(lesson => !lesson.IsSettings))
            AddLessonRow(AppLessons, lesson, null);

        foreach (var group in lessons.Where(lesson => lesson.IsSettings).GroupBy(lesson => lesson.SettingsGroup))
        {
            TextBlock? heading = null;
            if (group.Key is { Length: > 0 } title)
            {
                heading = new TextBlock
                {
                    Text = title,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Avalonia.Thickness(0, 12, 0, 4)
                };
                SettingsLessons.Children.Add(heading);
            }

            foreach (var lesson in group)
                AddLessonRow(SettingsLessons, lesson, heading);
        }
    }

    private void AddLessonRow(StackPanel panel, GuideService.Lesson lesson, TextBlock? heading)
    {
        var play = new Button();
        play.Click += (_, _) => _guide.PlayGuide(lesson.Path);
        var card = new FASettingsExpander { Description = lesson.Description, Footer = play };
        _rows.Add(new LessonRow(lesson, card, play, heading));
        panel.Children.Add(card);
    }

    private void Search_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (IsLoaded) FilterLessons();
    }

    private void FilterLessons()
    {
        var query = LessonSearch.Text?.Trim() ?? string.Empty;
        bool Matches(string? text) => text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
        foreach (var heading in SettingsLessons.Children.OfType<TextBlock>())
            heading.IsVisible = false;
        foreach (var row in _rows)
        {
            var lesson = row.Lesson;
            row.Card.IsVisible = Matches(lesson.Title) || Matches(lesson.Description) || Matches(lesson.SettingsGroup);
            if (row.Card.IsVisible && row.Group is not null) row.Group.IsVisible = true;
        }
        AppSection.IsVisible = AppLessons.Children.Any(child => child.IsVisible);
        SettingsSection.IsVisible = SettingsLessons.Children.Any(child => child.IsVisible);
        NoMatches.IsVisible = !AppSection.IsVisible && !SettingsSection.IsVisible;
    }

    private void Recommendation_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_recommendation is not null) _guide.PlayGuide(_recommendation.Path);
    }

    private void Task_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string route } && _guide.CanStartRoute(route)) _guide.StartRoute(route);
    }

    private void EndSnooze_OnClick(object? sender, RoutedEventArgs e)
    {
        _guide.SnoozedToday = false;
        SnoozeCard.IsVisible = false;
    }

    private async void Practice_OnClick(object? sender, RoutedEventArgs e)
    {
        await new FAContentDialog
        {
            Title = LR.C_Practice,
            Content = new TutorialPracticeView(),
            CloseButtonText = LR.C_ClosePractice
        }.ShowAsync(TopLevel.GetTopLevel(this));
    }

    private void OpenDocsLink_OnClick(object? sender, RoutedEventArgs e) =>
        IAppHost.GetService<IExternalLauncher>().TryOpenUri(DocsUrl);

    private void OpenVideosLink_OnClick(object? sender, RoutedEventArgs e) =>
        IAppHost.GetService<IExternalLauncher>().TryOpenUri(App.TutorialVideosUrl);

    private void DisplayModeComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DisplayModeComboBox.SelectedIndex >= 0)
            _guide.DisplayMode = (TutorialDisplayMode)DisplayModeComboBox.SelectedIndex;
    }

    private async void ResetGuideProgress_OnClick(object? sender, RoutedEventArgs e)
    {
        var result = await new FAContentDialog
        {
            Title = LR.C_ResetProgress,
            Content = LR.M_ResetProgress_Confirm,
            PrimaryButtonText = LR.C_Reset,
            CloseButtonText = LR.C_Cancel,
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(TopLevel.GetTopLevel(this));
        if (result != FAContentDialogResult.Primary)
            return;

        _guide.StopGuide();
        _guide.ResetGuideProgress();
        this.ShowSuccessToast(LR.C_ResetProgress_Done);
    }
}
