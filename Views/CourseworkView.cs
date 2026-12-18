using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Styling;
using IotExpertApp.Services.Coursework;
using IotExpertApp.ViewModels;
using static IotExpertApp.Views.DiagnosisStyle;

namespace IotExpertApp.Views;

public sealed partial class CourseworkView : UserControl {
    internal event Action? OpenMonitor;
    private readonly ScrollViewer consultation = new ScrollViewer {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly Grid columns = new Grid { ColumnSpacing = 16 };
    private readonly DecisionTreeView diagram = new DecisionTreeView();
    private readonly ContentControl heading = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private bool compact;
    private bool showTree;
    private CourseworkViewModel? model;
    private DiagnosisStyle ui = new DiagnosisStyle(false);

    public CourseworkView() {
        Grid page = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 14 };
        page.Children.Add(heading);
        Grid.SetRow(columns, 1);
        page.Children.Add(columns);
        columns.Children.Add(consultation);
        columns.Children.Add(diagram);
        Content = page;
        diagram.Preview += ShowPreview;
        diagram.Revise += index => { model?.Revise(index); };
        DataContextChanged += (_, _) => {
            if (model is not null) model.PropertyChanged -= Changed;
            model = DataContext as CourseworkViewModel;
            if (model is not null) model.PropertyChanged += Changed;
            Update();
        };
        ActualThemeVariantChanged += (_, _) => Update();
        SizeChanged += (_, e) => {
            if (compact == (e.NewSize.Width < 1020)) return;
            compact = e.NewSize.Width < 1020;
            LayoutPanes();
        };
        LayoutPanes();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(CourseworkViewModel.Feed)) UpdateStandChoices();
        if (e.PropertyName == nameof(CourseworkViewModel.Session) ||
            e.PropertyName == nameof(CourseworkViewModel.HasError) && model?.HasError == true) Update();
    }

    private void Update() {
        ui = new DiagnosisStyle(ActualThemeVariant == ThemeVariant.Dark);
        if (model is null) return;
        diagram.Update(model, ui);
        ShowSession();
    }

    private void LayoutPanes() {
        columns.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "38*,62*");
        Grid.SetColumn(diagram, compact ? 0 : 1);
        consultation.IsVisible = !compact || !showTree;
        diagram.IsVisible = !compact || showTree;
        bool automatic = model?.IsStand == true;
        string guide = model?.IsHistory == true ? "Открыта запись из истории проверок текущего подключения."
            : model?.IsDemo == true ? "Учебный пример OLED. Плата не используется."
            : automatic ? "Источник данных — стенд. Ручные ответы сохранены."
            : "Выберите ответы сами или откройте данные со стенда.";
        var title = Stack(3, ui.Text("Диагностика ESP32", compact ? 21 : 25, true),
            ui.Text(guide, 14, false, ui.Muted));
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        modes.Children.Add(ui.ActionButton("CourseworkManual", "Вручную", () => model?.OpenManual(), !automatic));
        modes.Children.Add(ui.ActionButton("CourseworkStand", "Со стенда", () => model?.OpenStand(), automatic));
        if (compact) {
            var swap = ui.ActionButton("CourseworkSwitch", showTree ? "К консультации" : "Дерево решений",
                () => { showTree = !showTree; LayoutPanes(); });
            swap.VerticalAlignment = VerticalAlignment.Center;
            heading.Content = Stack(8, title, Row(modes, swap));
        } else heading.Content = Row(title, modes);
    }

    private void ShowSession() {
        if (model is null) return;
        var content = new StackPanel { Spacing = 14 };
        if (model.HasError) content.Children.Add(ui.Text(model.ErrorText, 14, true, ui.Alert));
        var body = new StackPanel { Spacing = 11 };
        standChoices = null;
        if (model.IsStand) ShowStand(body);
        else if (model.Session?.Question is { } q) {
            var step = ui.Text($"Шаг {model.Route.Length + 1}   ·   {Section(q.Id)}", 14, true, ui.Accent);
            body.Children.Add(Named(step, "CourseworkMode"));
            if (model.ModeText != "Ручной ввод") body.Children.Add(ui.Text(model.ModeText, 13, false, ui.Muted));
            body.Children.Add(Named(ui.Text(q.Question, 21, true), "CourseworkQuestion"));
            foreach (CourseworkChoice c in model.Choices) {
                var label = Stack(4, ui.Text(c.Label, 15, true));
                if (Hint(c) is string help) label.Children.Add(ui.Text(help, 13, false, ui.Muted));
                Button b = ui.Button($"CourseworkChoice:{c.Slot}:{c.Value}",
                    Row(label, Icon("next", ui.Accent, 17)), () => model?.Answer(c.Slot, c.Value));
                b.MinHeight = 46;
                b.Padding = new Thickness(13, 10);
                b.Background = ui.Canvas;
                body.Children.Add(b);
            }
            if (model.HasStatus) {
                body.Children.Add(ui.Text("Ответы сохранены. Когда появятся сведения, выберите подходящий вариант.", 14, false, ui.Muted));
            }
        }
        if (model.Session?.Outcome is { } leaf) {
            string origin = model.ModeText == $"Учебный пример {leaf.Id}" ? "Учебный пример" : model.ModeText;
            string kind = CourseworkViewModel.OutcomeKindCaption(leaf.Kind);
            if (!model.IsStand) body.Children.Add(Named(ui.Text(origin + "   ·   " + kind, 14, true, ui.Accent), "CourseworkMode"));
            body.Children.Add(Named(ui.Text(model.OutcomeTitle, 20, true), "CourseworkOutcome"));
            body.Children.Add(DecisionViews(model.Session.Steps, leaf, false, model.Selection?.Finding.Message));
        }
        if (model.Session?.Question is null && model.Session?.Outcome is null && model.HasStatus)
            body.Children.Add(ui.Text(model.StatusText, 14, true, ui.Alert));
        var actions = new WrapPanel { ItemSpacing = 7, LineSpacing = 6 };
        if (model.CanGoBack) actions.Children.Add(ui.ActionButton("CourseworkBack", "Назад", () => model?.BackCommand.Execute(null)));
        if (model.HasQuestion) actions.Children.Add(ui.ActionButton("CourseworkUnknown", "Не знаю", () => model?.ChooseUnknownCommand.Execute(null)));
        if (!model.IsStand && (model.CanGoBack || model.HasStatus || model.HasError || model.ModeText != "Ручной ввод"))
            actions.Children.Add(ui.ActionButton("CourseworkReset", "Начать заново", () => model?.ResetCommand.Execute(null)));
        if (actions.Children.Count > 0) body.Children.Add(actions);
        content.Children.Add(ui.Box(body, 19));
        if (!model.IsStand) content.Children.Add(Examples());
        else if (!model.Feed.Connected) content.Children.Add(OledDemo());
        consultation.Content = content;
        consultation.Offset = default;
        showTree = false;
        LayoutPanes();
    }

    private Control Explain(CourseworkLeaf leaf) {
        var block = Stack(7, ui.Text("Что делать", 15, true, ui.Accent), ui.Text(leaf.Action, 15),
            ui.Text("Почему", 15, true, ui.Accent), ui.Text(leaf.Why));
        if (!string.IsNullOrEmpty(leaf.Source)) block.Children.Add(ui.Text("Источник признака — " + leaf.Source, 13, false, ui.Muted));
        return block;
    }

    private Control Examples() {
        Control Example(string id, string icon, string code, string title, string detail) {
            var symbol = new Border {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(8),
                Background = ui.Tint, VerticalAlignment = VerticalAlignment.Center,
                Child = Icon(icon, ui.Focus, 23)
            };
            var label = Stack(3, ui.Text(title, 15, true), ui.Text(detail, 13, false, ui.Muted));
            var item = Row(Row(symbol, label, "Auto,*", 12), Icon("next", ui.Muted));
            Button b = ui.Button(id, item, () => model?.LoadExample(code));
            b.Padding = new Thickness(12, 10);
            return b;
        }
        return Stack(9, ui.Text("Разобрать пример", 18, true),
            ui.Text("Выберите ситуацию, чтобы увидеть готовый маршрут и рекомендацию.", 14, false, ui.Muted),
            Example("CourseworkDemoDht", "climate", "CW-08", "Повторные ошибки DHT11",
                "Две попытки чтения датчика подряд завершились ошибкой."),
            Example("CourseworkDemoOled", "display", "CW-13", "OLED без изображения",
                "Кадр передан, но на экране нет рисунка."));
    }

    private void ShowPreview(string id) {
        if (model?.Tree is not { } tree || !tree.Leaves.TryGetValue(id, out var leaf)) return;
        standChoices = null;
        Control preview = Stack(11, Row(ui.Text("Просмотр правила  ·  " + id, 14, true, ui.Focus),
                ui.ActionButton("CourseworkCancelPreview", "К консультации", () => { diagram.EndPreview(); ShowSession(); })),
            ui.Text(leaf.Title, 20, true), DecisionViews(diagram.PreviewSteps(id), leaf, true),
            ui.Text("Учебный пример заменит сохранённые ответы ручного опроса.", 13, false, ui.Muted),
            ui.ActionButton("CourseworkApply", "Загрузить пример " + id, () => model?.LoadExample(id), true));
        consultation.Content = ui.Box(preview, 18);
        consultation.Offset = default;
        showTree = false;
        LayoutPanes();
    }

    private static string Section(string id) => id switch {
        "profile" => "Выбор устройства", "quality" => "Проверка данных", "domain" => "Область диагностики",
        "transport_target" or "check_target" or "observation_target" => "Выбор объекта", _ => "Результат наблюдения"
    };

    private static string? Hint(CourseworkChoice c) => (c.Slot, c.Value) switch {
        ("profile", "esp32") => "Проверить связь, показания датчиков или работу модулей.",
        ("profile", "unsupported") => "Узнать, почему правила ESP32 здесь неприменимы.",
        ("domain", "transport") => "USB-порт, ошибки формата и пропуски в данных.",
        ("domain", "observation") => "Датчики DHT11, PIR и перезапуск контроллера.",
        ("domain", "check") => "Дисплей, карта памяти, реле, световой или ИК-вход.",
        _ => null
    };
}
