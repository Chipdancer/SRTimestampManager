using System;
using System.Globalization;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Formats user-facing numbers with the current locale while keeping API parsing
    /// culture-invariant.
    /// </summary>
    public static class NumberFormatter
    {
        public static string FormatCount(long value, IFormatProvider? provider = null) =>
            value.ToString("N0", provider ?? CultureInfo.CurrentCulture);

        public static string FormatCount(int value, IFormatProvider? provider = null) =>
            FormatCount((long)value, provider);

        public static string FormatDecimal(
            double? value,
            int maxDecimalPlaces = 2,
            IFormatProvider? provider = null)
        {
            if (!value.HasValue)
            {
                return "?";
            }

            string format = maxDecimalPlaces <= 0
                ? "0"
                : "0." + new string('#', maxDecimalPlaces);
            return value.Value.ToString(format, provider ?? CultureInfo.CurrentCulture);
        }

        public static string FormatDuration(TimeSpan elapsed, int decimalPlaces = 1)
        {
            string format = "0." + new string('0', Math.Max(0, decimalPlaces));
            return elapsed.TotalSeconds.ToString(format, CultureInfo.CurrentCulture);
        }

        public static string FormatScore(
            string? value,
            int maxDecimalPlaces = 2,
            IFormatProvider? provider = null)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "?";
            }

            return double.TryParse(
                value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double score)
                ? FormatDecimal(score, maxDecimalPlaces, provider)
                : value;
        }
    }
}
