using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using System.Linq;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Enums;
using SecRandom.Core.Icons;
using SecRandom.Services.Guide;
using LR = SecRandom.Langs.SettingsPages.Tutorial.Resources;

namespace SecRandom.Views.SettingsPages.Tutorial;

[PageInfo(PageId, FluentIcons.BookFilled, location: PageLocation.Bottom)]
public partial class TutorialSettingsPage : UserControl
{
    public const string PageId = "settings.tutorial";

    public TutorialSettingsPage()
    {
        InitializeComponent();
        var guide = IAppHost.GetService<GuideService>();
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
}
