using System;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Chooses a singular or plural word from a count. Zero uses the plural form.
    /// </summary>
    public static class Pluralize
    {
        public static string Word(long count, string singular, string? plural = null) =>
            count == 1 ? singular : plural ?? singular + "s";

        public static string Count(long count, string singular, string? plural = null) =>
            $"{NumberFormatter.FormatCount(count)} {Word(count, singular, plural)}";
    }
}
