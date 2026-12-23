using System;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Alternates the console shade for consecutive one-line-per-item rows. The first row in a
    /// block keeps the base color; the next row with the same base uses its dark counterpart.
    /// </summary>
    public sealed class RowColorAlternator
    {
        private ConsoleColor? _baseColor;
        private bool _useDarkShade;

        public ConsoleColor Next(ConsoleColor baseColor)
        {
            if (_baseColor != baseColor)
            {
                _baseColor = baseColor;
                _useDarkShade = false;
            }

            ConsoleColor color = _useDarkShade && TryGetDarkShade(baseColor, out ConsoleColor dark)
                ? dark
                : baseColor;
            _useDarkShade = !_useDarkShade;
            return color;
        }

        public void Reset()
        {
            _baseColor = null;
            _useDarkShade = false;
        }

        public static bool TryGetDarkShade(ConsoleColor color, out ConsoleColor dark)
        {
            switch (color)
            {
                case ConsoleColor.Black:
                case ConsoleColor.DarkBlue:
                case ConsoleColor.DarkGreen:
                case ConsoleColor.DarkCyan:
                case ConsoleColor.DarkRed:
                case ConsoleColor.DarkMagenta:
                case ConsoleColor.DarkYellow:
                case ConsoleColor.DarkGray:
                    dark = color;
                    return false;
                case ConsoleColor.White:
                    dark = ConsoleColor.Gray;
                    return true;
                case ConsoleColor.Gray:
                    dark = ConsoleColor.DarkGray;
                    return true;
                case ConsoleColor.Yellow:
                    dark = ConsoleColor.DarkYellow;
                    return true;
                case ConsoleColor.Cyan:
                    dark = ConsoleColor.DarkCyan;
                    return true;
                case ConsoleColor.Magenta:
                    dark = ConsoleColor.DarkMagenta;
                    return true;
                case ConsoleColor.Blue:
                    dark = ConsoleColor.DarkBlue;
                    return true;
                case ConsoleColor.Green:
                    dark = ConsoleColor.DarkGreen;
                    return true;
                case ConsoleColor.Red:
                    dark = ConsoleColor.DarkRed;
                    return true;
                default:
                    dark = color;
                    return false;
            }
        }
    }
}
