using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using Microsoft.Extensions.DependencyInjection;
using SecRandom.Core.Views;
using SecRandom.Views.SettingsPages.More;

namespace SecRandom.Views;

internal sealed class ShortcutSettingsView : ViewBase
{
    internal const string Id = "settings.more.shortcuts";
    internal static ShortcutSettingsView? Current { get; private set; }

    public ShortcutSettingsView([FromKeyedServices(Id)] UserControl page)
    {
        Header = Langs.SettingsPages.Shortcut.Resources.Page_Title;
        Content = page;
        AttachedToVisualTree += (_, _) => Current = this;
        DetachedFromVisualTree += (_, _) =>
        {
            if (ReferenceEquals(Current, this)) Current = null;
        };
    }

    internal void FocusSetting(string controlId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (Current != this || Content is not ShortcutSettingsPage page) return;
            var target = page.FindControl<Control>(controlId) switch
            {
                ShortcutCard card => card.FindControl<Button>("Capture"),
                FASettingsExpander { Footer: ToggleSwitch toggle } => (Control)toggle,
                _ => null
            };
            if (target is not { IsEffectivelyVisible: true }) return;
            target.BringIntoView();
            target.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }
}
