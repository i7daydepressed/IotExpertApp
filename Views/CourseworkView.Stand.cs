using Avalonia.Controls;
using IotExpertApp.Services.Coursework;
using static IotExpertApp.Views.DiagnosisStyle;

namespace IotExpertApp.Views;

public sealed partial class CourseworkView {
    private WrapPanel? standChoices;

    private void UpdateStandChoices() {
        if (standChoices is null || model is not { IsStand: true } vm) return;
        standChoices.Children.Clear();
        standChoices.IsVisible = !vm.IsHistory && vm.Feed.Decisions.Length > 1;
        if (!standChoices.IsVisible) return;
        foreach (var option in vm.Feed.Decisions)
            standChoices.Children.Add(ui.ActionButton("StandCase:" + option.Key,
                option.Finding.Title + " · " + option.Caption, () => vm.OpenStand(option.Key),
                option.Key == vm.Selection?.Key));
    }

    private void ShowStand(StackPanel body) {
        var vm = model!;
        var selected = vm.Selection;
        var back = ui.ActionButton("GoToMonitor", "К стенду", () => OpenMonitor?.Invoke());
        string source = selected?.Source ?? "Данные стенда";
        if (vm.IsHistory) source = "История · " + source;
        body.Children.Add(Row(Named(ui.Text(source, 14, true,
            vm.IsHistory ? ui.Alert : vm.IsDemo ? ui.Focus : ui.Accent), "CourseworkMode"), back));
        if (selected is null) {
            body.Children.Add(ui.Text(vm.Feed.Status, 17, true));
            if (!vm.Feed.Connected)
                body.Children.Add(ui.Text("На вкладке «Стенд» выберите порт и подключитесь. Для проверки дисплея нажмите «Проверить» на карточке OLED, запустите тест и ответьте, виден ли рисунок.", 14, false, ui.Muted));
            return;
        }

        if (vm.IsHistory) {
            body.Children.Add(ui.ActionButton("StandCurrent", "К текущим результатам", () => vm.OpenStand()));
        } else {
            standChoices = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
            body.Children.Add(standChoices);
            UpdateStandChoices();
        }
        if (selected.Run.Outcome is not null) return;
        if (selected.IsPassed) {
            body.Children.Add(Row(Icon("check", ui.Accent, 21),
                Named(ui.Text(selected.Finding.Title + " · Проверка пройдена", 20, true, ui.Accent), "StandPassed"), "Auto,*"));
            body.Children.Add(DecisionViews(selected.Run.Steps, null, false, selected.Finding.Message));
        } else {
            body.Children.Add(ui.Text(selected.Finding.Title, 20, true));
            body.Children.Add(ui.Text(selected.Finding.Message, 15));
        }
    }

    private Control OledDemo() {
        var options = new WrapPanel { ItemSpacing = 7, LineSpacing = 6 };
        foreach (string answer in new[] { "Да", "Нет", "Неясно" })
            options.Children.Add(ui.ActionButton("StandDemo:" + answer, answer, () => model?.OledDemo(answer)));
        var group = Stack(9, ui.Text("Учебная проверка OLED", 17, true, ui.Focus),
            ui.Text("Синтетическая запись без платы. Передача кадра и возврат экрана подтверждены. Выберите ответ оператора.", 14, false, ui.Muted),
            ui.Text("Были видны рамка, диагонали и OLED TEST?", 15, true), options);
        return ui.Box(group, 17);
    }
}
