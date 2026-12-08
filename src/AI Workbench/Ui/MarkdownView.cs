using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AIWorkbench.Ui;

/// <summary>Small local renderer. No HTML, scripts, remote images or navigation.</summary>
public sealed class MarkdownView : RichTextBox
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(MarkdownView), new PropertyMetadata("", Update));
    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public MarkdownView()
    {
        IsReadOnly = true; BorderThickness = new Thickness(0); Background = Brushes.Transparent;
        Padding = new Thickness(0); IsDocumentEnabled = true;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
    }
    private static void Update(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (MarkdownView)d;
        var doc = new FlowDocument { PagePadding = new Thickness(0) };
        doc.SetResourceReference(FlowDocument.FontFamilyProperty, "WorkbenchFont");
        doc.SetResourceReference(FlowDocument.FontSizeProperty, "WorkbenchFontSize");
        char fence = '\0'; int fenceLength = 0;
        string language = "";
        var codeLines = new List<string>();
        foreach (var line in ((string?)e.NewValue ?? "").Replace("\r", "").Split('\n'))
        {
            if (fence != '\0') {
                var trimmed = line.Trim();
                if (line.TakeWhile(c => c == ' ').Count() <= 3 && trimmed.Length >= fenceLength && trimmed.All(c => c == fence)) {
                    AddCode(doc, string.Join("\n", codeLines), language); codeLines.Clear(); fence = '\0';
                } else codeLines.Add(line);
                continue;
            }
            var opening = Regex.Match(line, @"^ {0,3}(`{3,}|~{3,})(.*)$");
            if (opening.Success) {
                fence = opening.Groups[1].Value[0]; fenceLength = opening.Groups[1].Length;
                language = opening.Groups[2].Value.Trim();
                continue;
            }
            var paragraph = new Paragraph { Margin = new Thickness(0, 1, 0, 4) };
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
        if (fence != '\0') AddCode(doc, string.Join("\n", codeLines), language);
        view.Document = doc;
    }

    private static void AddCode(FlowDocument document, string code, string language)
    {
        var body = new StackPanel();
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0,0,0,6) };
        var text = new TextBox {
            Text = code, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"), FontSize = 13, Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.FromRgb(220,226,234)), BorderThickness = new Thickness(0), Padding = new Thickness(0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var copy = new Button { Content = new System.Windows.Shapes.Path {
                Data = Geometry.Parse("M 4,3 V 1 H 13 V 11 H 11 M 1,4 H 10 V 14 H 1 Z"),
                Width = 14, Height = 14, Stretch = Stretch.Uniform, StrokeThickness = 1.2,
                Stroke = new SolidColorBrush(Color.FromRgb(180,190,202)), StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false },
            ToolTip = UiText.Get("CopyCodeHint"), Width = 24, Height = 24,
            Padding = new Thickness(3), Margin = new Thickness(0),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            IsEnabled = code.Length > 0 };
        System.Windows.Automation.AutomationProperties.SetName(copy, UiText.Get("CopyCode"));
        // Focusing an embedded button otherwise asks the outer RichTextBox to reveal itself.
        copy.RequestBringIntoView += (_, e) => e.Handled = true;
        copy.Click += (_, _) => {
            try {
                // Copy the payload directly: changing the TextBox selection can scroll the chat.
                var data = new DataObject(DataFormats.UnicodeText, code);
                var copying = new DataObjectCopyingEventArgs(data, false);
                text.RaiseEvent(copying);
                if (copying.CommandCancelled) return;
                Clipboard.SetDataObject(copying.DataObject, true);
                copy.ToolTip = UiText.Get("CodeCopied");
            } catch (System.Runtime.InteropServices.ExternalException) { copy.ToolTip = UiText.Get("ClipboardUnavailable"); }
        };
        DockPanel.SetDock(copy, Dock.Right); header.Children.Add(copy);
        header.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(language) ? UiText.Get("CodeBlock") : language,
            FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(180,190,202)),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(header); body.Children.Add(text);
        var frame = new Border { Child = body, BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromRgb(74,81,91)), Background = new SolidColorBrush(Color.FromRgb(16,19,24)),
            CornerRadius = new CornerRadius(4), Padding = new Thickness(8) };
        document.Blocks.Add(new BlockUIContainer(frame) { Margin = new Thickness(0,4,0,8) });
    }
}
