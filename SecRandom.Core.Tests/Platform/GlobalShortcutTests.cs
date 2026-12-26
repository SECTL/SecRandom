using Avalonia.Input;
using Microsoft.Extensions.DependencyInjection;
using SecRandom.Platforms;
using SecRandom.Platforms.Abstractions;
using SecRandom.Platforms.Linux;
using SecRandom.Platforms.MacOs;
using SecRandom.Platforms.Windows;
using SecRandom.Services.Desktop;
using Tmds.DBus.Protocol;

namespace SecRandom.Core.Tests.Platform;

public class GlobalShortcutTests
{
    [Fact]
    public void DesktopRootsExposeTheirOwnRegistrationCapability()
    {
        IPlatformServiceRoot[] roots = [new WindowsPlatformServiceRoot(), new MacOsPlatformServiceRoot(),
            new LinuxPlatformServiceRoot(), PlatformServiceRootStub.Instance];
        foreach (var root in roots)
        {
            using var provider = new ServiceCollection().AddPlatformServices(root).BuildServiceProvider();
            Assert.Equal(root.Capabilities.SupportsGlobalShortcuts, root.GlobalShortcuts != null);
            Assert.Same(root.GlobalShortcuts, provider.GetService<IPlatformGlobalShortcuts>());
        }
        Assert.IsType<WindowsGlobalShortcuts>(roots[0].GlobalShortcuts);
        Assert.IsType<MacOsGlobalShortcuts>(roots[1].GlobalShortcuts);
        Assert.Null(roots[3].GlobalShortcuts);
    }

    [Fact]
    public void WaylandTakesPrecedenceOverXWayland()
    {
        Assert.IsType<PortalGlobalShortcuts>(LinuxGlobalShortcuts.Select("Wayland", null, ":0"));
        Assert.IsType<PortalGlobalShortcuts>(LinuxGlobalShortcuts.Select(null, "wayland-1", ":0"));
        Assert.IsType<X11GlobalShortcuts>(LinuxGlobalShortcuts.Select("x11", null, ":1"));
        Assert.Null(LinuxGlobalShortcuts.Select(null, null, null));
    }

    [Fact]
    public void PortableConfigPreservesControlAndMapsMetaToTheLocalKey()
    {
        var gesture = ShortcutKeys.FromEvent(new KeyEventArgs
        {
            Key = Key.D7, KeyModifiers = KeyModifiers.Meta | KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift
        })!.Value;
        Assert.Equal("Ctrl+Alt+Shift+Win+7", ShortcutKeys.Format(gesture));
        Assert.Equal("Ctrl+Option+Shift+Command+7", ShortcutKeys.Format(gesture, PlatformKind.MacOs));
        Assert.Equal("Ctrl+Alt+Shift+Super+7", ShortcutKeys.Format(gesture, PlatformKind.Linux));
        Assert.Equal(gesture, ShortcutKeys.Parse(" option + CTRL + command + shift + 7 "));
        Assert.Equal(gesture, ShortcutKeys.Parse("Win+alt+SHIFT+Ctrl+7"));
        Assert.Equal(6912u, MacOsGlobalShortcuts.Modifiers(gesture.Modifiers));
        Assert.Equal((ushort)77, X11GlobalShortcuts.Modifiers(gesture.Modifiers));
        Assert.Equal("CTRL+ALT+SHIFT+LOGO+7", PortalGlobalShortcuts.Trigger(gesture));
        Assert.Null(ShortcutKeys.FromEvent(new KeyEventArgs { Key = Key.LWin }));
        Assert.Null(ShortcutKeys.Parse("Ctrl+F25"));
        Assert.Null(ShortcutKeys.Parse("Ctrl++"));
        Assert.Null(ShortcutKeys.Parse("Win+Ctrl+Unknown"));
    }

    [Theory]
    [InlineData("a", 65, 0, 97, "a")]
    [InlineData("F1", 112, 122, 0xffbe, "F1")]
    [InlineData("F20", 131, 90, 0xffd1, "F20")]
    [InlineData("F24", 135, -1, 0xffd5, "F24")]
    [InlineData("enter", 13, 36, 0xff0d, "Return")]
    [InlineData("pageUp", 33, 116, 0xff55, "Page_Up")]
    [InlineData("Space", 32, 49, 32, "space")]
    public void KeyNamesMapToNativeCodes(string name, int windows, int mac, int linux, string portal)
    {
        var gesture = ShortcutKeys.Parse("Ctrl+" + name)!.Value;
        Assert.Equal((uint)windows, WindowsGlobalShortcuts.VirtualKey(gesture.Key));
        Assert.Equal(mac < 0 ? null : (uint?)mac, MacOsGlobalShortcuts.KeyCode(gesture.Key));
        Assert.Equal((uint)linux, X11GlobalShortcuts.KeySym(gesture.Key));
        Assert.Equal("CTRL+" + portal, PortalGlobalShortcuts.Trigger(gesture));
    }

    [Fact]
    public void PortalReturnsTheAssignedShortcutAndLeavesUnassignedActionsLocal()
    {
        var response = new Tmds.DBus.Protocol.Array<Struct<string, Dict<string, VariantValue>>>
        {
            new("QuickDraw", new() { ["trigger_description"] = "Super+Q" }),
            new("StartRollCall", new() { ["trigger_description"] = "" }),
            new("OpenRollCallPage", new() { ["description"] = "Draw" })
        };
        var bound = PortalGlobalShortcuts.ReadBindings(response);
        Assert.Single(bound);
        Assert.Equal("Super+Q", bound["QuickDraw"]);
    }
}
