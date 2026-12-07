using System.Globalization;
using System.Resources;

namespace AIWorkbenchForVisualStudio;

internal static class UiText
{
    private static readonly ResourceManager Resources = new("AIWorkbench.Localization.Strings", typeof(UiText).Assembly);
    private static CultureInfo? selected;

    internal static void Select(string? name)
    {
        if (string.IsNullOrEmpty(name) || name == "auto") { selected = null; return; }
        try { selected = CultureInfo.GetCultureInfo(name); }
        catch (CultureNotFoundException) { selected = null; }
    }

    internal static string Get(string key) => Resources.GetString(key, selected ?? CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException(key);
}
