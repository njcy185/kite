using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace Kite.Views;

/// <summary>能把搜索词标出来的 TextBlock：命中片段加浅黄底色并加粗（大小写不敏感）</summary>
public class HighlightTextBlock : TextBlock
{
    private static readonly Brush HitBrush = CreateHitBrush();

    public static readonly DependencyProperty SourceTextProperty = DependencyProperty.Register(
        nameof(SourceText), typeof(string), typeof(HighlightTextBlock),
        new FrameworkPropertyMetadata(string.Empty, OnContentChanged));

    public static readonly DependencyProperty HighlightProperty = DependencyProperty.Register(
        nameof(Highlight), typeof(string), typeof(HighlightTextBlock),
        new FrameworkPropertyMetadata(string.Empty, OnContentChanged));

    public string SourceText
    {
        get => (string)GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public string Highlight
    {
        get => (string)GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((HighlightTextBlock)d).Rebuild();

    private void Rebuild()
    {
        Inlines.Clear();

        var text = SourceText ?? string.Empty;
        if (text.Length == 0) return;

        var key = (Highlight ?? string.Empty).Trim();
        if (key.Length == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        var start = 0;
        while (start < text.Length)
        {
            var hit = text.IndexOf(key, start, StringComparison.OrdinalIgnoreCase);
            if (hit < 0) break;

            if (hit > start) Inlines.Add(new Run(text[start..hit]));
            Inlines.Add(new Run(text.Substring(hit, key.Length))
            {
                Background = HitBrush,
                FontWeight = FontWeights.SemiBold
            });
            start = hit + key.Length;
        }

        if (start < text.Length) Inlines.Add(new Run(text[start..]));
    }

    private static Brush CreateHitBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
        brush.Freeze();
        return brush;
    }
}
