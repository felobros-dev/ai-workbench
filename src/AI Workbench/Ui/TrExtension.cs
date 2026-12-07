using System;
using System.Windows.Markup;

namespace AIWorkbenchForVisualStudio.Ui;

[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    private readonly string key;
    public TrExtension(string key) { this.key = key; }
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.Get(key);
}
