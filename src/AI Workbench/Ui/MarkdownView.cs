using System;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AIWorkbenchForVisualStudio.Ui;

/// <summary>Small local renderer. No HTML, scripts, remote images or navigation.</summary>
public sealed class MarkdownView : RichTextBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(MarkdownView), new PropertyMetadata("", Update));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public MarkdownView()
    {
        IsReadOnly = true; BorderThickness = new Thickness(0); Background = Brushes.Transparent;
        Padding = new Thickness(0); IsDocumentEnabled = false;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }
    private static void Update(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (MarkdownView)d;
        var doc = new FlowDocument { PagePadding = new Thickness(0) };
        doc.SetResourceReference(FlowDocument.FontFamilyProperty, "WorkbenchFont");
        doc.SetResourceReference(FlowDocument.FontSizeProperty, "WorkbenchFontSize");
        bool code = false;
        foreach (var line in ((string?)e.NewValue ?? "").Replace("\r", "").Split('\n'))
        {
            if (line.StartsWith("```", StringComparison.Ordinal)) { code = !code; continue; }
            var paragraph = new Paragraph { Margin = new Thickness(0, 1, 0, 4) };
            if (code) { paragraph.FontFamily = new FontFamily("Consolas"); paragraph.Inlines.Add(new Run(line)); }
            else
            {
                var content = line;
                var heading = Regex.Match(content, @"^(#{1,4})\s+(.*)$");
                if (heading.Success) { paragraph.FontWeight = FontWeights.SemiBold; paragraph.FontSize = 18 - heading.Groups[1].Length; content = heading.Groups[2].Value; }
                foreach (var piece in Regex.Split(content, @"(`[^`]+`|\*\*[^*]+\*\*)"))
                {
                    if (piece.StartsWith("**") && piece.EndsWith("**") && piece.Length >= 4) paragraph.Inlines.Add(new Bold(new Run(piece.Substring(2, piece.Length - 4))));
                    else if (piece.StartsWith("`") && piece.EndsWith("`") && piece.Length >= 2) paragraph.Inlines.Add(new Run(piece.Substring(1, piece.Length - 2)) { FontFamily = new FontFamily("Consolas") });
                    else paragraph.Inlines.Add(new Run(piece));
                }
            }
            doc.Blocks.Add(paragraph);
        }
        view.Document = doc;
    }
}
