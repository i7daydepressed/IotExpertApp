using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using IotExpertApp.Services.Coursework;
using static IotExpertApp.Views.DiagnosisStyle;

namespace IotExpertApp.Views;

public sealed partial class CourseworkView {
    // Карточка использует один путь для всех трёх представлений. Переключение не меняет сеанс.
    private Control DecisionViews(IReadOnlyList<CourseworkStep> steps, CourseworkLeaf? leaf, bool preview,
        string? observation = null) {
        var ink = preview ? ui.Focus : ui.Accent;
        var highlight = preview ? ui.Tint : ui.Selection;
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 4 };
        var panel = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var buttons = new List<Button>();
        void Select(int index) {
            for (int i = 0; i < buttons.Count; i++) {
                bool active = i == index;
                buttons[i].Background = active ? highlight : ui.Canvas;
                buttons[i].BorderBrush = active ? ink : ui.Line;
                ((TextBlock)buttons[i].Content!).Foreground = active ? ink : ui.Muted;
            }
            panel.Content = index switch {
                1 => Frames(steps, preview),
                2 => Production(steps, leaf, preview),
                _ => Result()
            };
        }
        void AddTab(string id, string caption) {
            int index = buttons.Count;
            var label = ui.Text(caption, 13, true);
            label.TextAlignment = TextAlignment.Center;
            var button = ui.Button("Coursework" + id + "Tab", label, () => Select(index));
            button.Padding = new Thickness(3, 7);
            Grid.SetColumn(button, index);
            buttons.Add(button);
            tabs.Children.Add(button);
        }
        Control Result() {
            var content = Stack(7);
            if (!string.IsNullOrWhiteSpace(observation))
                content.Children.Add(ui.Text(observation, 14));
            content.Children.Add(ui.Text(preview ? "Условия правила" : "Подтверждённые условия", 15, true, ink));
            foreach (var step in steps)
                content.Children.Add(Row(Icon("check", ink, 14), ui.Text(step.Label), "Auto,*"));
            if (leaf is not null) content.Children.Add(Explain(leaf));
            else content.Children.Add(ui.Text("Путь завершён на объекте. Для успешной проверки отдельного листа нет.", 14, false, ui.Muted));
            return content;
        }
        AddTab("Result", "Результат");
        AddTab("Frames", "Фреймы");
        AddTab("Production", "Продукция");
        Select(0);
        return Stack(12, tabs, panel);
    }

    private Control Frames(IReadOnlyList<CourseworkStep> steps, bool preview) {
        var ink = preview ? ui.Focus : ui.Accent;
        var list = Stack(8, Row(ui.Text("Фрейм", 13, true, ui.Muted),
            ui.Text("Слот и значение", 13, true, ui.Muted), "38*,62*", 12));
        foreach (var group in steps.GroupBy(step => step.Frame)) {
            var values = Stack(9);
            foreach (var step in group) {
                var pair = Named(ui.Text(step.Slot + " = " + step.Value, 13, true, ink), "FrameSlot:" + step.Slot);
                ToolTip.SetTip(pair, step.Question);
                values.Children.Add(Stack(3, pair, ui.Text(step.Label, 13)));
            }
            list.Children.Add(new Border { Background = ui.Line, Height = 1 });
            var frame = ui.Text(group.Key, 14, true);
            frame.VerticalAlignment = VerticalAlignment.Top;
            list.Children.Add(Row(frame, values, "38*,62*", 12));
        }
        return list;
    }

    private Control Production(IReadOnlyList<CourseworkStep> steps, CourseworkLeaf? leaf, bool preview) {
        if (leaf is null)
            return ui.Text("Проверка пройдена. Для этого результата нет конечной продукции. В разделе «Фреймы» показаны подтверждённые значения.", 14);
        var ink = preview ? ui.Focus : ui.Accent;
        var clause = "ЕСЛИ  " + string.Join("\nИ  ", steps.Select(step => step.Slot + " = " + step.Value))
            + "\nТО  " + CourseworkKnowledge.OutcomeFactId + " = " + leaf.Id;
        var text = Named(ui.Text(clause, 15, true), "StandProduction");
        text.LineHeight = 24;
        var rule = ui.Box(text, 13);
        rule.Background = ui.Canvas;
        return Stack(9, ui.Text(preview ? "Условия и вывод правила" : "Сработавшее правило", 15, true, ink),
            rule, ui.Text("Рекомендация", 15, true, ink), ui.Text(leaf.Action, 15));
    }
}
