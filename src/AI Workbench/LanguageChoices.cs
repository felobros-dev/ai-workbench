using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace AIWorkbenchForVisualStudio;

internal sealed class LocalNameAttribute : DisplayNameAttribute
{
    public LocalNameAttribute(string key) : base(key) { }
    public override string DisplayName => UiText.Get(base.DisplayName);
}

internal sealed class LocalDescriptionAttribute : DescriptionAttribute
{
    public LocalDescriptionAttribute(string key) : base(key) { }
    public override string Description => UiText.Get(base.Description);
}

public sealed class LanguageChoices : StringConverter
{
    private static readonly string[] Codes = { "auto", "en", "it", "es", "fr" };
    private static string Label(string code) => code == "auto" ? UiText.Get("MatchVisualStudio") : CultureInfo.GetCultureInfo(code).NativeName;
    public override bool GetStandardValuesSupported(ITypeDescriptorContext context) => true;
    public override bool GetStandardValuesExclusive(ITypeDescriptorContext context) => true;
    public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext context) => new(Codes);
    public override object? ConvertTo(ITypeDescriptorContext context, CultureInfo culture, object value, Type destinationType)
        => context != null && destinationType == typeof(string) && value is string code && Codes.Contains(code) ? Label(code) : base.ConvertTo(context, culture, value, destinationType);
    public override object? ConvertFrom(ITypeDescriptorContext context, CultureInfo culture, object value)
        => value is string text ? Codes.FirstOrDefault(c => text == c || text == Label(c)) ?? text : base.ConvertFrom(context, culture, value);
}
