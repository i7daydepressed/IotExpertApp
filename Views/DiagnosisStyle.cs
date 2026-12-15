using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace IotExpertApp.Views;

// Палитра действует только в разделе диагностики.
internal sealed class DiagnosisStyle(bool dark) {
    private static readonly Cursor Hand = new Cursor(StandardCursorType.Hand);
    public readonly IBrush Panel = Brush.Parse(dark ? "#1D2025" : "#FFFFFF");
    public readonly IBrush Canvas = Brush.Parse(dark ? "#15181C" : "#F6F8FB");
    public readonly IBrush Ink = Brush.Parse(dark ? "#F3F6FB" : "#172C40");
    public readonly IBrush Muted = Brush.Parse(dark ? "#B7C3CE" : "#526579");
    public readonly IBrush Line = Brush.Parse(dark ? "#414A56" : "#D7E0E9");
    public readonly IBrush Edge = Brush.Parse(dark ? "#75869A" : "#9FADBE");
    public readonly IBrush Accent = Brush.Parse(dark ? "#65E1CF" : "#006E65");
    public readonly IBrush Selection = Brush.Parse(dark ? "#103E3B" : "#E0F5F1");
    public readonly IBrush Group = Brush.Parse(dark ? "#283442" : "#E6EEF6");
    public readonly IBrush Focus = Brush.Parse(dark ? "#89BFFF" : "#175EAE");
    public readonly IBrush Tint = Brush.Parse(dark ? "#1D3350" : "#EBF4FF");
    public readonly IBrush Alert = Brush.Parse(dark ? "#FFC58F" : "#934416");

    public TextBlock Text(string text, double size = 14, bool bold = false, IBrush? color = null) =>
        new TextBlock {
            Text = text, Foreground = color ?? Ink, FontSize = size,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        };

    public Border Box(Control child, int pad = 16) => new Border {
        Child = child, Padding = new Thickness(pad), Background = Panel,
        CornerRadius = new CornerRadius(12), BorderBrush = Line, BorderThickness = new Thickness(1)
    };

    public Button Button(string id, Control content, Action click, string? tip = null) {
        Button b = Named(new Button {
            Content = content, Background = Panel, Foreground = Ink,
            BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 7),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = Hand
        }, id);
        b.Click += (_, _) => click();
        if (tip is not null) {
            AutomationProperties.SetName(b, tip);
            ToolTip.SetTip(b, new TextBlock { Text = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 350 });
        }
        return b;
    }

    public Button ActionButton(string id, string label, Action click, bool primary = false) {
        Button b = Button(id, Text(label, 13, true, primary ? Brushes.White : Ink), click);
        if (primary) b.BorderBrush = b.Background = Brush.Parse("#00746B");
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    public static T Named<T>(T c, string id) where T : Control {
        AutomationProperties.SetAutomationId(c, id);
        return c;
    }

    public static Grid Row(Control left, Control right, string columns = "*,Auto", int gap = 9) {
        Grid row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns), ColumnSpacing = gap };
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }

    public static StackPanel Stack(int gap, params Control[] children) {
        StackPanel p = new StackPanel { Spacing = gap };
        foreach (Control child in children) p.Children.Add(child);
        return p;
    }

    public static Control Icon(string name, IBrush color, int size = 18) {
        string path = name switch {
            "display" => "M2,3 H22 V17 H2 Z M8,21 H16 M12,17 V21 M6,7 H18 M6,11 H12",
            "climate" => "M10,14 V5 A3,3 0 0 1 16,5 V14 A5,5 0 1 1 10,14 M13,18 V9 M5,6 H7 M5,10 H7",
            "tree" => "M9,2 H15 V8 H9 Z M12,8 V12 M5,16 V12 H19 V16 M2,16 H8 V22 H2 Z M16,16 H22 V22 H16 Z",
            "check" => "M3,12 L9,18 L21,5",
            "down" => "M5,9 L12,16 L19,9",
            "back" => "M16,5 L9,12 L16,19",
            _ => "M9,5 L16,12 L9,19"
        };
        return new Viewbox {
            Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center,
            Child = new Avalonia.Controls.Shapes.Path {
                Data = Geometry.Parse(path), Width = 24, Height = 24,
                Stroke = color, StrokeThickness = 2,
                StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round
            }
        };
    }
}
