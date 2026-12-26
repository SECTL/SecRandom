using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using SecRandom.Controls;
using SecRandom.Core.Services.Profiles;
using SecRandom.ViewModels.MainPages;
using static SecRandom.ViewModels.MainPages.RollCallPageViewModel;

namespace SecRandom.Views.MainPages;

/// <summary>Each flyout owns a draft: dismissing it must not change the active draw.</summary>
public sealed class MultiListButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public MultiListButton()
    {
        MinWidth = 48;
        Padding = new Thickness(4, 0);
        Cursor = new Cursor(StandardCursorType.Hand);
        HorizontalContentAlignment = HorizontalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        Content = new TextBlock
        {
            Text = Text("C_MultiSelect"),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        ToolTip.SetTip(this, Text("C_MultiList"));
        AutomationProperties.SetName(this, Text("C_MultiList"));
        var popup = new Flyout();
        popup.Opening += (_, _) =>
        {
            if (DataContext is RollCallPageViewModel vm) popup.Content = CreatePicker(vm, popup);
        };
        Flyout = popup;
    }

    private static Control CreatePicker(RollCallPageViewModel vm, Flyout popup)
    {
        var order = new List<DrawListKey>();
        var included = vm.SelectedLists.ToHashSet();
        var choices = new StackPanel { Spacing = 2 };
        var summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = .8 };
        var apply = new Button { Content = Text("C_ApplyLists"), Classes = { "accent" }, MinWidth = 76,
            HorizontalContentAlignment = HorizontalAlignment.Center };
        var manage = new Button { Content = Text("C_ManageLists"), Classes = { "subtle" } };
        manage.Click += (_, _) => { popup.Hide(); vm.OpenListSettingsCommand.Execute(null); };
        apply.Click += (_, _) => { popup.Hide(); vm.ApplyListPicker(order, included); };
        var indices = new Dictionary<DrawListKey, TextBlock>();
        void Refresh()
        {
            var index = 0;
            foreach (var key in order)
                indices[key].Text = included.Contains(key) ? (++index).ToString() : string.Empty;
            summary.Text = string.Format(Text("M_SelectedLists"), index);
            apply.IsEnabled = index != 0;
        }

        void Move(int from, int to)
        {
            var key = order[from];
            order.RemoveAt(from);
            order.Insert(to, key);
            choices.Children.Move(from, to);
            Refresh();
        }

        foreach (var choice in vm.Choices)
        {
            if (choice.Key is not { } key) continue;
            order.Add(key);
            var handle = new RosterDragHandle();
            handle.Moved += Move;
            var number = new TextBlock { FontWeight = FontWeight.SemiBold, Opacity = .65, VerticalAlignment = VerticalAlignment.Center };
            var check = new CheckBox { IsChecked = included.Contains(key), HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock { Text = choice.Label, TextTrimming = TextTrimming.CharacterEllipsis } };
            ToolTip.SetTip(check, choice.Label);
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) included.Add(key);
                else included.Remove(key);
                Refresh();
            };
            indices.Add(key, number);
            Grid.SetColumn(check, 1);
            Grid.SetColumn(number, 2);
            choices.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                ColumnSpacing = 4, Children = { handle, check, number } });
        }
        Refresh();
        return new StackPanel
        {
            Width = 278, Spacing = 10,
            Children =
            {
                Row(new TextBlock { Text = Text("C_MultiList"), VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, manage),
                new TextBlock { Text = Text("M_PickLists"), TextWrapping = TextWrapping.Wrap, FontSize = 13, Opacity = .72 },
                new ScrollViewer { MaxHeight = 280, Content = choices },
                new Separator(), Row(summary, apply)
            }
        };
    }

    private static Grid Row(Control left, Control right)
    {
        Grid.SetColumn(right, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { left, right } };
    }
}
