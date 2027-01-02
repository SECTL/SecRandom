using System.Collections.ObjectModel;
using SecRandom.Helpers;

namespace SecRandom.Services.Draw;

internal static class DrawFilterOptions
{
    public static IEnumerable<string> Names(IEnumerable<string?> values) => values
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value!.Trim())
        .Distinct(StringComparer.Ordinal)
        .OrderBy(NaturalNameKey.Create);

    public static void Replace(ObservableCollection<string> target, IEnumerable<string?> values,
        params string[] fixedOptions)
    {
        var options = fixedOptions.Concat(Names(values)).ToArray();
        if (target.SequenceEqual(options)) return;
        target.Clear();
        foreach (var option in options) target.Add(option);
    }
}
