using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace AIWorkbenchForVisualStudio.Ui;

internal static class TerminalFonts
{
    internal static readonly string[] Families = Fonts.SystemFontFamilies
        .Where(FitsTerminalCells).Select(font => font.Source)
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name).ToArray();

    private static bool FitsTerminalCells(FontFamily family)
    {
        try {
            var face = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!face.TryGetGlyphTypeface(out var glyphs) || glyphs.Symbol) return false;
            var map = glyphs.CharacterToGlyphMap;
            var widths = glyphs.AdvanceWidths;
            if (!map.TryGetValue(' ', out var space) || widths[space] <= 0) return false;
            var cell = widths[space];
            for (int c = '!'; c <= '~'; c++) {
                if (!map.TryGetValue(c, out var glyph) || glyph == 0 || widths[glyph] != cell) return false;
            }
            return true;
        } catch (FileFormatException) { return false; }
          catch (IOException) { return false; }
    }

    internal static string Resolve(string saved)
    {
        var match = Families.FirstOrDefault(name => string.Equals(name, saved, StringComparison.OrdinalIgnoreCase));
        if (match != null) return match;
        if (string.Equals(saved, "Lucida Sans Unicode", StringComparison.OrdinalIgnoreCase) && Families.Contains("Lucida Console"))
            return "Lucida Console";
        return Families.Contains("Consolas") ? "Consolas" : Families.FirstOrDefault() ?? "Consolas";
    }
}
