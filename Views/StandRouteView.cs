using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using IotExpertApp.Services.Coursework;
using IotExpertApp.ViewModels;
using static IotExpertApp.Views.DiagnosisStyle;

namespace IotExpertApp.Views;

// Краткая сводка на «Стенде» и переход непосредственно из карточки проверки.
internal sealed class StandRouteView : UserControl {
    private readonly bool checkOnly;
    private readonly Action open;
    private CourseworkViewModel? model;
    private bool historyOpen;

    internal StandRouteView(Action open, bool checkOnly = false) {
        this.open = open;
        this.checkOnly = checkOnly;
        DataContextChanged += (_, _) => {
            if (model is not null) model.PropertyChanged -= Changed;
            model = DataContext as CourseworkViewModel;
            if (model is not null) model.PropertyChanged += Changed;
            Render();
        };
        ActualThemeVariantChanged += (_, _) => Render();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(CourseworkViewModel.Feed) ||
            checkOnly && e.PropertyName == nameof(CourseworkViewModel.LatestCheck)) Render();
    }

    private void ShowPath(string? key = null, bool history = false) {
        if (model is null) return;
        if (history && key is not null) model.OpenHistory(key);
        else model.OpenStand(key);
        open();
    }

    private void Render() {
        if (model is null) { Content = null; return; }
        var feed = model.Feed;
        var ui = new DiagnosisStyle(ActualThemeVariant == ThemeVariant.Dark);
        if (checkOnly) {
            var item = model.LatestCheck;
            IsVisible = item is not null;
            Content = item is null ? null : Stack(5,
                ui.Text($"{item.Finding.Title} · {item.Caption}\n{item.Source}", 13, true, ui.Accent),
                ui.ActionButton("StandCheckPath", "Показать путь в дереве", () => ShowPath(item.Key), true));
            return;
        }

        if (feed.History.IsDefaultOrEmpty) historyOpen = false;
        int count = feed.Decisions.Length;
        var heading = Row(Icon("tree", ui.Accent, 18),
            ui.Text("Экспертная диагностика" + (count == 0 ? "" : $"  ·  {count}"), 15, true, ui.Accent), "Auto,*");
        var summary = Stack(7);
        if (count == 0) {
            var button = ui.ActionButton("StandOpenPath", feed.Connected ? "Открыть дерево" : "Учебная проверка OLED",
                () => ShowPath(), true);
            summary.Children.Add(Row(Stack(5, heading, ui.Text(feed.Status)), button, "*,Auto", 15));
        } else {
            var hint = ui.Text("Выберите строку для перехода к дереву.", 13, false, ui.Muted);
            hint.HorizontalAlignment = HorizontalAlignment.Right;
            summary.Children.Add(Row(heading, hint, "Auto,*"));
            if (feed.ActiveSource is not null) summary.Children.Add(ui.Text(feed.Status, 14, true, ui.Focus));
            foreach (var item in feed.Decisions)
                summary.Children.Add(ResultRow(ui, item, false));
        }
        if (!feed.History.IsDefaultOrEmpty) AddHistory(summary, ui, feed);
        Content = ui.Box(summary, 13);
    }

    private Button ResultRow(DiagnosisStyle ui, StandDecision item, bool history) {
        string id = history ? "StandHistory:" + item.Key : "StandResult:" + (item.ModuleId ?? item.Key);
        var name = Stack(2, ui.Text(item.Finding.Title, 14, true), ui.Text(item.Source, 12, false, ui.Muted));
        string result = item.Run.RuleId is string code && item.Finding.Kind == StandFindingKind.Rule
            ? DecisionTreeView.ShortName(code, item.Finding.Message) : item.Finding.Message;
        var label = Row(name, ui.Text(result), "174,*", 12);
        var ink = item.IsPassed ? ui.Accent : item.Finding.Kind switch {
            StandFindingKind.Conflict or StandFindingKind.Insufficient => ui.Alert,
            StandFindingKind.Unsupported => ui.Muted,
            _ => ui.Focus
        };
        var codeLabel = ui.Text(item.Caption, 13, true, ink);
        var badge = new Border {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 4),
            Background = item.IsPassed ? ui.Selection : item.Finding.Kind == StandFindingKind.Rule ? ui.Tint : ui.Canvas,
            VerticalAlignment = VerticalAlignment.Center,
            Child = item.IsPassed ? Row(Icon("check", ink, 15), codeLabel, "Auto,Auto", 5) : codeLabel
        };
        var right = Row(badge, Icon("next", ui.Muted, 16), "Auto,Auto", 8);
        string description = $"{item.Finding.Title} · {item.Source} · {item.Caption}\n{item.Finding.Message}";
        var button = ui.Button(id, Row(label, right), () => ShowPath(item.Key, history), description);
        button.Background = ui.Canvas;
        button.Padding = new Thickness(11, 6);
        return button;
    }

    private void AddHistory(StackPanel summary, DiagnosisStyle ui, StandFeed feed) {
        var history = new ScrollViewer {
            MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var arrow = new ContentControl();
        var title = ui.Text($"История проверок  ·  {feed.History.Length}", 13, true, ui.Muted);
        var toggle = ui.Button("StandHistoryToggle", Row(arrow, title, "Auto,*", 6), () => {
            historyOpen = !historyOpen;
            UpdateHistory();
            // На узком экране список раскрывается ниже видимой области. Только явный клик двигает страницу.
            if (historyOpen) Dispatcher.UIThread.Post(() => {
                if (history.IsEffectivelyVisible) history.BringIntoView();
            }, DispatcherPriority.Loaded);
        });
        AutomationProperties.SetName(toggle, title.Text);
        toggle.BorderThickness = new Thickness(0);
        toggle.Padding = new Thickness(1, 4);
        void UpdateHistory() {
            arrow.Content = Icon(historyOpen ? "down" : "next", ui.Muted, 15);
            history.IsVisible = historyOpen;
            if (!historyOpen || history.Content is not null) return;
            var list = Stack(5);
            foreach (var item in feed.History) list.Children.Add(ResultRow(ui, item, true));
            history.Content = list;
        }
        UpdateHistory();
        summary.Children.Add(toggle);
        summary.Children.Add(history);
    }
}
