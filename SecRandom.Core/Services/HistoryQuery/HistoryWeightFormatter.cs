using System.Globalization;

namespace SecRandom.Core.Services.HistoryQuery;

internal static class HistoryWeightFormatter
{
    public static string Format(double? weight, CultureInfo culture)
    {
        if (weight is not { } value)
            return string.Empty;

        // Fair draws use millionths. Smaller custom weights still need to stay distinct from zero.
        var format = Math.Abs(value) is > 0 and < 0.000001 ? "G6" : "0.00####";
        return value.ToString(format, culture);
    }
}
