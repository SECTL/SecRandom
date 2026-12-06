using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using System.Linq;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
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

    public TutorialSettingsPage()
    {
        InitializeComponent();
        var guide = IAppHost.GetService<GuideService>();
        DisableTutorialsToggle.IsChecked = guide.IsAutoPlayDisabled;
        DisableTutorialsToggle.PropertyChanged += (_, e) =>
        {
            if (e.Property == ToggleButton.IsCheckedProperty)
                guide.IsAutoPlayDisabled = DisableTutorialsToggle.IsChecked == true;
        };
        var lessons = guide.GetLessons();
        foreach (var lesson in lessons.Where(lesson => !lesson.IsSettings))
            AppLessons.Children.Add(CreateLessonRow(guide, lesson));

        foreach (var group in lessons.Where(lesson => lesson.IsSettings).GroupBy(lesson => lesson.SettingsGroup))
        {
            if (group.Key is { Length: > 0 } title)
            {
                SettingsLessons.Children.Add(new TextBlock
                {
                    Text = title,
                    FontWeight = FontWeight.SemiBold,
                    Margin = new Avalonia.Thickness(0, 12, 0, 4)
                });
            }

            foreach (var lesson in group)
                SettingsLessons.Children.Add(CreateLessonRow(guide, lesson));
        }
    }

    private static FASettingsExpander CreateLessonRow(GuideService guide, GuideService.Lesson lesson)
    {
        var play = new Button { Content = LR.C_Play };
        AutomationProperties.SetName(play, $"{LR.C_Play} · {lesson.Title}");
        play.Click += (_, _) => guide.PlayGuide(lesson.Path);
        return new FASettingsExpander
        {
            Header = lesson.Title,
            Description = lesson.Description,
            Footer = play
        };
    }

    private void OpenDocsLink_OnClick(object? sender, RoutedEventArgs e) =>
        IAppHost.GetService<IExternalLauncher>().TryOpenUri(DocsUrl);

    private void OpenVideosLink_OnClick(object? sender, RoutedEventArgs e) =>
        IAppHost.GetService<IExternalLauncher>().TryOpenUri(App.TutorialVideosUrl);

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

        var guide = IAppHost.GetService<GuideService>();
        guide.StopGuide();
        guide.ResetGuideProgress();
        this.ShowSuccessToast(LR.C_ResetProgress_Done);
    }
}
