using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using IotExpertApp.Services.Coursework;
using IotExpertApp.ViewModels;
using static IotExpertApp.Views.DiagnosisStyle;

namespace IotExpertApp.Views;

/// <summary>Показывает путь консультации или временный просмотр отдельной продукции.</summary>
internal sealed class DecisionTreeView : UserControl {
    internal event Action<string>? Preview;
    internal event Action<int>? Revise;
    private readonly Dictionary<string, (CourseworkNode Node, CourseworkOption Answer)> parents = new();
    private readonly HashSet<string> expanded = new();
    private readonly HashSet<string> route = new();
    private readonly ScrollViewer scroll = new ScrollViewer {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Grid layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
    private readonly ContentControl toolbar = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private CourseworkViewModel? model;
    private DiagnosisStyle ui = new DiagnosisStyle(false);
    private string? preview;
    private bool details;
    private double width;
    private Canvas drawing = new Canvas();

    internal DecisionTreeView() {
        Grid.SetRow(scroll, 1);
        layout.Children.Add(toolbar);
        layout.Children.Add(scroll);
        SizeChanged += (_, e) => {
            var next = Math.Max(536, Math.Floor(e.NewSize.Width) - 34);
            if (next == width) return;
            width = next;
            RenderContent(true);
        };
    }

    internal void Update(CourseworkViewModel vm, DiagnosisStyle style) {
        model = vm;
        ui = style;
        preview = null;
        details = false;
        parents.Clear();
        expanded.Clear();
        if (vm.Tree is { } tree) {
            foreach (var node in tree.Nodes.Values)
                foreach (var answer in node.Options)
                    parents.Add(answer.Next, (node, answer));
            var target = vm.Session?.Outcome?.Id ?? vm.Session?.Question?.Id;
            foreach (var m in Modules(tree))
                if (m.Id == target || m.Options.Any(o => o.Next == target)) expanded.Add(m.Id);
        }
        if (Content is not Border frame) {
            frame = ui.Box(layout, 0);
            frame.ClipToBounds = true;
            Content = frame;
        }
        frame.Background = ui.Canvas;
        frame.BorderBrush = ui.Line;
        RenderContent(true);
    }

    internal void EndPreview() {
        if (model is not null) Update(model, ui);
    }

    // В дереве диагностики конечные вопросы пятого уровня относятся к модулям стенда.
    private static IEnumerable<CourseworkNode> Modules(CourseworkKnowledge tree) =>
        tree.Nodes.Values.Where(n => n.Options.All(o => tree.Leaves.ContainsKey(o.Next)));

    private IEnumerable<(CourseworkNode Node, CourseworkOption Answer)> Ancestors(string id) {
        while (parents.TryGetValue(id, out var item)) {
            yield return item;
            id = item.Node.Id;
        }
    }

    // В просмотре берём условия именно синей ветви, даже если в сеансе выбран другой лист.
    internal CourseworkStep[] PreviewSteps(string id) => Ancestors(id).Reverse().Select(item =>
        new CourseworkStep(item.Node.Id, item.Node.Frame, item.Node.Question,
            item.Answer.Value, item.Answer.Label)).ToArray();

    private void RenderContent(bool center = false) {
        if (model?.Tree is not { } tree || width < 1) return;
        double previousY = scroll.Offset.Y;
        var modules = Modules(tree).ToArray();
        bool all = modules.All(n => expanded.Contains(n.Id));
        string selected = preview ?? model.Session?.Outcome?.Id ?? model.Session?.Question?.Id ?? tree.Root;
        route.Clear();
        route.Add(selected);
        foreach (var (node, _) in Ancestors(selected)) route.Add(node.Id);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!details) {
            actions.Children.Add(ui.ActionButton("CourseworkTree", all ? "Свернуть ветви" : "Все ветви", () => {
                expanded.Clear();
                if (!all) expanded.UnionWith(modules.Select(n => n.Id));
                else expanded.UnionWith(modules.Where(n => route.Contains(n.Id)).Select(n => n.Id));
                RenderContent(true);
            }));
        }
        if (preview is null && model.HasRoute) actions.Children.Add(ui.ActionButton("CourseworkAnswers",
            details ? "К дереву" : (model.IsStand ? "Факты" : "Ответы") + $" ({model.Route.Length})",
            () => { details = !details; RenderContent(true); }));
        var heading = Row(Icon("tree", ui.Accent, 20),
            ui.Text(details ? (model.IsStand ? "Факты проверки" : "Мои ответы") : "Дерево решений", 18, true), "Auto,*");
        var guide = details && model.IsStand ? "Поля фреймов заполнены по данным проверки. Для изменения условий откройте ручной опрос."
            : details ? "Выберите ответ, чтобы вернуться к вопросу. Следующие ответы будут сброшены."
            : preview is not null ? $"Просмотр {preview}. Синим показаны условия выбранного правила."
            : model.IsStand && model.Selection is { } selection ? selection.Run.RuleId is { } rule
                ? $"Зелёным показан путь к {rule}. Выберите другой лист для сравнения."
                : "Для этого результата нет отдельного правила. Выделены только известные шаги."
            : "Число рядом с объектом показывает, сколько в нём правил. Нажмите, чтобы их раскрыть.";
        toolbar.Content = new Border {
            Child = Stack(7, Row(heading, actions), ui.Text(guide, 13, false, ui.Muted)),
            CornerRadius = new CornerRadius(11, 11, 0, 0),
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = ui.Line, Background = ui.Panel,
            Padding = new Thickness(16, 12, 16, 13)
        };
        if (details) {
            var list = Named(new StackPanel { Width = width, Margin = new Thickness(14), Spacing = 9 }, "CourseworkRoute");
            foreach (var (answer, index) in model.Route.Select((row, i) => (row, i))) {
                var info = Stack(5, ui.Text(answer.Number + ". " + answer.Question, 14, false, ui.Muted),
                    ui.Text(answer.Answer, 15, true), ui.Text(answer.Fact, 13, false, ui.Muted));
                if (model.IsStand) list.Children.Add(ui.Box(info, 12));
                else list.Children.Add(ui.Button("CourseworkRevise:" + index,
                    Row(info, Icon("back", ui.Accent)), () => Revise?.Invoke(index), "Изменить ответ"));
            }
            scroll.Content = list;
            scroll.Offset = default;
            return;
        }

        drawing = Named(new Canvas { Width = width, Margin = new Thickness(14, 14, 14, 18) }, "CourseworkMap");
        if (tree.Root == "profile" && tree.Nodes.TryGetValue("domain", out var domain) && domain.Options.Length == 3 &&
            tree.Nodes["profile"].Options.Select(o => o.Next).SequenceEqual(new[] { "quality", "OUT-01" }) &&
            tree.Nodes.TryGetValue("quality", out var quality) &&
            quality.Options.Select(o => o.Next).SequenceEqual(new[] { "domain", "OUT-02", "OUT-03" }) &&
            domain.Options.All(o => tree.Nodes.TryGetValue(o.Next, out var group) &&
                group.Options.All(t => modules.Any(m => m.Id == t.Next))) &&
            new[] { "OUT-01", "OUT-02", "OUT-03" }.All(tree.Leaves.ContainsKey)) {
            DrawTree(tree, domain);
        } else {
            // Другая структура базы остаётся доступной в виде списка путей.
            double y = 0;
            foreach (var item in tree.Leaves.Values.OrderBy(l => l.Id)) {
                Leaf(item, 0, y, width, item.Title);
                y += 52;
            }
            drawing.Height = y;
        }
        scroll.Content = drawing;
        if (!center) {
            var surface = drawing;
            Dispatcher.UIThread.Post(() => {
                if (ReferenceEquals(scroll.Content, surface)) scroll.Offset = new Vector(0, previousY);
            }, DispatcherPriority.Loaded);
        } else {
            scroll.Offset = default;
            var target = drawing.Children.FirstOrDefault(c => c.Tag as string == selected);
            if (target is not null) Dispatcher.UIThread.Post(() => {
                if (target.Parent == drawing && !details) {
                    double y = Canvas.GetTop(target);
                    if (y + target.Height + 38 > scroll.Viewport.Height)
                        scroll.Offset = new Vector(0, y - scroll.Viewport.Height + target.Height + 48);
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private IBrush Active => preview is null ? ui.Accent : ui.Focus;
    private IBrush Selected => preview is null ? ui.Selection : ui.Tint;

    private void DrawTree(CourseworkKnowledge tree, CourseworkNode domain) {
        const double gap = 18, h = 36;
        double col = (width - 2 * gap) / 3;
        double left = col + gap, right = 2 * left, middle = width / 2;
        double l = col / 2;
        // Три верхних уровня. Служебные листья завершают свой путь раньше предметных ветвей.
        Connect("quality", middle, 36, middle, 58);
        Connect("domain", middle, 94, middle, 116);
        Connect("OUT-01", left + col, 18, right, 18);
        Connect("OUT-02", left, 76, col, 76);
        Connect("OUT-03", left + col, 76, right, 76);
        Place("profile", left, 0, col, h, "Профиль устройства");
        Place("quality", left, 58, col, h, "Стенд ESP32");
        Place("domain", left, 116, col, h, "Данных достаточно");
        Leaf(tree.Leaves["OUT-01"], right, 0, col, "Иной профиль", true);
        Leaf(tree.Leaves["OUT-02"], 0, 58, col, "Мало данных", true);
        Leaf(tree.Leaves["OUT-03"], right, 58, col, "Противоречие", true);

        double height = 0;
        // Прокладываем активные линии последними, чтобы соседние ветви не перекрывали общий участок.
        foreach (var (group, index) in domain.Options.Select((o, i) => (o.Next, i)).OrderBy(p => route.Contains(p.Next))) {
            double x = index * left;
            Connect(group, middle, 152, x + l, 184, 168);
        }
        foreach (var (option, index) in domain.Options.Select((o, i) => (o, i))) {
            CourseworkNode group = tree.Nodes[option.Next];
            double x = index * left;
            Place(group.Id, x, 184, col, h, ShortName(group.Id, option.Label), true);
            double y = 234;
            double start = 220;
            foreach (var item in group.Options) {
                var obj = tree.Nodes[item.Next];
                double nodeX = x + 17;
                bool open = expanded.Contains(obj.Id);
                bool hit = route.Contains(obj.Id);
                double trunk = x + 6;
                var row = Row(ui.Text(ShortName(obj.Id, item.Label), 14, true, hit ? Active : ui.Ink),
                    Row(ui.Text(obj.Options.Length.ToString(), 12, true, hit ? Active : ui.Muted),
                        Icon(open ? "down" : "next", hit ? Active : ui.Muted, 15), "Auto,Auto", 4));
                var button = ui.Button("CourseworkBranch:" + obj.Id, row, () => {
                    if (!expanded.Remove(obj.Id)) expanded.Add(obj.Id);
                    RenderContent();
                }, item.Label + (open ? " · Свернуть" : " · Показать правила"));
                button.Padding = new Thickness(10, 4, 7, 4);
                if (hit) { button.Background = Selected; button.BorderBrush = Active; }
                Connect(obj.Id, trunk, start, nodeX, y + 18, y + 18, false);
                if (hit && start != 220) Connect(obj.Id, trunk, 220, trunk, y + 18);
                start = y + 18;
                Put(button, obj.Id, nodeX, y, col - 17, 36);
                y += 44;
                if (open) {
                    double from = y - 8;
                    foreach (var optionLeaf in obj.Options) {
                        var leaf = tree.Leaves[optionLeaf.Next];
                        string caption = ShortName(leaf.Id, optionLeaf.Label);
                        double leafHeight = caption.Length > (col < 210 ? 14 : 21) ? 62 : 48;
                        double cy = y + leafHeight / 2;
                        Connect(leaf.Id, nodeX + 6, from, nodeX + 16, cy, cy, false);
                        if (route.Contains(leaf.Id)) Connect(leaf.Id, nodeX + 6, start + 18, nodeX + 6, cy);
                        Leaf(leaf, nodeX + 16, y, col - 33, caption, false, leafHeight);
                        from = cy;
                        y += leafHeight + 6;
                    }
                    y += 3;
                }
            }
            height = Math.Max(height, y - 6);
        }
        drawing.Height = height;
    }

    private void Connect(string id, double x1, double y1, double x2, double y2, double? bend = null, bool vertical = true) {
        bool hit = route.Contains(id);
        var points = new Points { new Point(x1, y1) };
        if (bend is double y) {
            points.Add(new Point(x1, y));
            if (vertical) points.Add(new Point(x2, y));
        }
        points.Add(new Point(x2, y2));
        var edge = new Avalonia.Controls.Shapes.Polyline {
            Points = points, Stroke = hit ? Active : ui.Edge, StrokeThickness = hit ? 2.6 : 1.4,
            StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round, IsHitTestVisible = false
        };
        drawing.Children.Add(edge);
    }

    private void Place(string id, double x, double y, double w, double h, string label, bool group = false) {
        bool hit = route.Contains(id);
        bool here = preview is null && model?.Session?.Question?.Id == id;
        var text = ui.Text(label, 14, true, hit ? Active : ui.Ink);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        var box = new Border {
            Background = hit ? Selected : group ? ui.Group : ui.Panel,
            BorderBrush = hit ? Active : ui.Line, BorderThickness = new Thickness(here ? 2 : 1),
            CornerRadius = new CornerRadius(8), Child = text
        };
        if (model?.Tree?.Nodes.TryGetValue(id, out var node) == true) ToolTip.SetTip(box, node.Question);
        Put(box, id, x, y, w, h);
    }

    private void Leaf(CourseworkLeaf leaf, double x, double y, double w, string label, bool early = false, double h = 48) {
        bool hit = route.Contains(leaf.Id);
        var code = ui.Text(leaf.Id, 12, true, hit ? Active : ui.Muted);
        var name = ui.Text(label, 13, hit, hit ? Active : ui.Ink);
        name.MaxLines = 2;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Control text = early ? Row(code, name, "Auto,*", 6) : Stack(1, code, name);
        if (hit && !early) text = Row(text, Icon("check", Active, 15), "*,Auto", 2);
        var b = ui.Button("CourseworkLeaf:" + leaf.Id, text, () => {
            preview = leaf.Id;
            RenderContent(true);
            Preview?.Invoke(leaf.Id);
        }, leaf.Id + " · " + leaf.Title + "\n" + parents[leaf.Id].Answer.Label);
        b.Padding = new Thickness(8, 2);
        b.Background = hit ? Selected : ui.Panel;
        b.BorderBrush = hit ? Active : ui.Line;
        b.BorderThickness = new Thickness(hit ? 2 : 1);
        Put(b, leaf.Id, x, y, w, early ? 36 : h);
    }

    private void Put(Control control, string id, double x, double y, double w, double h) {
        control.Tag = id;
        control.Width = w;
        control.Height = h;
        Canvas.SetTop(control, y);
        Canvas.SetLeft(control, x);
        drawing.Children.Add(control);
    }

    // Короткие подписи только для схемы. Полные условия, вывод и связи берутся из базы.
    internal static string ShortName(string id, string fallback) => id switch {
        "transport_target" => "Связь", "observation_target" => "Наблюдения", "check_target" => "Проверки",
        "port" => "Порт", "stream" => "Поток данных", "runtime" => "Запуск ESP32",
        "actuator" => "Реле", "light" => "Световой вход", "ir" => "ИК-вход",
        "CW-01" => "Порт не появился", "CW-02" => "Порт занят", "CW-03" => "Тайм-аут",
        "CW-04" => "Ошибка формата", "CW-05" => "Пропуск кадра", "CW-06" => "Первый сбой",
        "CW-07" => "Сбой после успеха", "CW-08" => "Серия ошибок", "CW-09" => "Расхождение",
        "CW-10" => "Питание не подтверждено", "CW-11" => "Новый запуск",
        "CW-12" => "Ошибка передачи", "CW-13" => "Нет рисунка", "CW-14" => "Сбой возврата",
        "CW-15" => "Стартовый тест", "CW-16" => "Ошибка записи или чтения",
        "CW-17" => "Сбой очистки", "CW-18" => "Тест пройден", "CW-19" => "Нет щелчка",
        "CW-20" => "Сбой возврата", "CW-21" => "Есть щелчок", "CW-22" => "Нет реакции",
        "CW-23" => "Нет реакции", _ => fallback
    };
}
