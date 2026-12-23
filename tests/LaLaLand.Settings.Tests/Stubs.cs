// Minimal stand-ins so the linked sources compile without WinUI. They must keep the behaviour Normalize relies on.
namespace LaLaLand.Controls
{
    /// <summary>The real class (Controls/LyricColors.cs) builds WinUI brushes.</summary>
    internal static class LyricColors
    {
        public static uint Parse(string? value)
        {
            string hex = value?.Trim().TrimStart('#') ?? "";
            return hex.Length is 6 or 8 && uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out uint rgb) ? rgb & 0xFFFFFF : 0xFFFFFF;
        }

        public static string Hex(uint rgb) => $"#{rgb:X6}";

        public static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;
    }
}

namespace LaLaLand.Services
{
    /// <summary>Declared in LyricsService.cs, which this project does not need.</summary>
    public enum LyricPreference { Balanced, PreferWordTiming, PreferTranslation }
}
