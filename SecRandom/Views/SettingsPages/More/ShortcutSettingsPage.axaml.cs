using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using FluentAvalonia.UI.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Attributes;
using SecRandom.Core.Icons;
using SecRandom.Core.Services.FeatureConfiguration;
using SecRandom.Services.Desktop;
using LR = SecRandom.Langs.SettingsPages.Shortcut.Resources;

namespace SecRandom.Views.SettingsPages.More;

[PageInfo(PageId, FluentIcons.KeyboardFilled, isHide: true)]
public partial class ShortcutSettingsPage : MoreSettingsPageBase
{
    internal const string PageId = "settings.more.shortcuts";
    private readonly GlobalShortcutService? _shortcuts = IAppHost.TryGetService<GlobalShortcutService>();

    public ShortcutSettingsPage() : base(shortcuts: true)
    {
        InitializeComponent();
        foreach (ShortcutCard card in Cards.Children)
            card.ShortcutChanged += RefreshCards;
        Loaded += (_, _) =>
        {
            if (_shortcuts != null) _shortcuts.StatusChanged += RefreshCards;
            RefreshCards();
        };
        Unloaded += (_, _) =>
        {
            if (_shortcuts != null) _shortcuts.StatusChanged -= RefreshCards;
        };
    }

    public bool IsQuickDrawAvailable => IAppHost.TryGetService<FeatureRuntimeSnapshot>()
        ?.IsEnabled(StartupFeatureCatalog.QuickDraw) != false;

    internal void FocusSetting(string controlId)
    {
        Control? target = this.FindControl<Control>(controlId) switch
        {
            ShortcutCard card => card.FindControl<Button>("Capture"),
            FASettingsExpander { Footer: ToggleSwitch toggle } => toggle,
            _ => null
        };
        if (target is not { IsEffectivelyVisible: true }) return;
        target.BringIntoView();
        target.Focus(NavigationMethod.Tab);
    }

    private void Cards_OnSizeChanged(object? sender, SizeChangedEventArgs e) =>
        Cards.Columns = Math.Clamp((int)((e.NewSize.Width + 10) / 260), 1, 3);

    protected override void OnSettingsChanged(string? name)
    {
        if (name is null or nameof(Settings.EnableShortcut)) RefreshCards();
    }

    private void RefreshCards()
    {
        var cards = Cards.Children.Cast<ShortcutCard>().Where(card => card.IsVisible).ToArray();
        foreach (var card in cards)
        {
            var gesture = ShortcutKeys.Parse(card.Shortcut);
            var duplicate = gesture == null ? null : cards.FirstOrDefault(other =>
                other != card && ShortcutKeys.Parse(other.Shortcut) == gesture);
            var status = gesture == null && !string.IsNullOrWhiteSpace(card.Shortcut) ? LR.C_Invalid
                : Settings.EnableShortcut && gesture.HasValue ? _shortcuts?.GetStatus(gesture.Value) : null;
            card.ShowStatus(duplicate?.Title, status);
        }
    }
}
