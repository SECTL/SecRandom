using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Input;
using SecRandom.Platforms.Abstractions;

namespace SecRandom.Services.Desktop;

internal static class ShortcutKeys
{
    private static readonly Dictionary<Key, string> NamedKeys = new()
    {
        [Key.Space] = "Space", [Key.Tab] = "Tab", [Key.Enter] = "Enter", [Key.Delete] = "Delete",
        [Key.Home] = "Home", [Key.End] = "End", [Key.PageUp] = "PageUp", [Key.PageDown] = "PageDown",
        [Key.Left] = "Left", [Key.Up] = "Up", [Key.Right] = "Right", [Key.Down] = "Down"
    };

    public static ShortcutGesture? FromEvent(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (e.Key - Key.D0))).ToString(),
            >= Key.A and <= Key.Z or >= Key.F1 and <= Key.F24 => e.Key.ToString(),
            _ => NamedKeys.GetValueOrDefault(e.Key)
        };
        if (key == null) return null;
        var modifiers = ShortcutModifiers.None;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control)) modifiers |= ShortcutModifiers.Control;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) modifiers |= ShortcutModifiers.Alt;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) modifiers |= ShortcutModifiers.Shift;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta)) modifiers |= ShortcutModifiers.Meta;
        return new(modifiers, key);
    }

    public static ShortcutGesture? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = ShortcutModifiers.None;
        foreach (var part in parts[..^1])
        {
            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ShortcutModifiers.Control,
                "ALT" or "OPTION" => ShortcutModifiers.Alt,
                "SHIFT" => ShortcutModifiers.Shift,
                "WIN" or "SUPER" or "META" or "CMD" or "COMMAND" => ShortcutModifiers.Meta,
                _ => ShortcutModifiers.None
            };
            if (modifier == ShortcutModifiers.None) return null;
            modifiers |= modifier;
        }
        var key = parts[^1].ToUpperInvariant() switch
        {
            [var c] when char.IsAsciiLetterOrDigit(c) => c.ToString(),
            ['F', .. var n] when n.Length <= 2 && int.TryParse(n, out var f) && f is >= 1 and <= 24 => $"F{f}",
            _ => NamedKeys.Values.FirstOrDefault(value => value.Equals(parts[^1], StringComparison.OrdinalIgnoreCase))
        };
        return key == null ? null : new(modifiers, key);
    }

    // The persisted spelling is shared between systems, even when the keycaps use local names.
    public static string Format(ShortcutGesture gesture, PlatformKind platform = PlatformKind.Windows)
    {
        var parts = new List<string>();
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Control)) parts.Add("Ctrl");
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Alt)) parts.Add(platform == PlatformKind.MacOs ? "Option" : "Alt");
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Shift)) parts.Add("Shift");
        if (gesture.Modifiers.HasFlag(ShortcutModifiers.Meta)) parts.Add(platform switch
        {
            PlatformKind.MacOs => "Command", PlatformKind.Linux => "Super", _ => "Win"
        });
        parts.Add(gesture.Key);
        return string.Join('+', parts);
    }
}
