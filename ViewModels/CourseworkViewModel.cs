using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IotExpertApp.Services.Coursework;

namespace IotExpertApp.ViewModels;

public sealed record CourseworkChoice(string Slot, string Value, string Label);
public sealed record CourseworkRouteRow(string Number, string Question, string Answer, string Fact);

public sealed partial class CourseworkViewModel : ViewModelBase {
    private readonly List<CourseworkAnswer> answers = new List<CourseworkAnswer>();
    private CourseworkEngine? engine;
    private CourseworkRun? run;
    private string? exampleId;
    private bool exampleEdited;

    [ObservableProperty] private CourseworkChoice[] choices = [];
    [ObservableProperty] private CourseworkRouteRow[] route = [];
    [ObservableProperty] private string modeText = "Ручной ввод";
    [ObservableProperty] private string questionText = "";
    [ObservableProperty] private string questionDetail = "";
    [ObservableProperty] private string outcomeTitle = "";
    [ObservableProperty] private string outcomeAction = "";
    [ObservableProperty] private string outcomeWhy = "";
    [ObservableProperty] private string outcomeSource = "";
    [ObservableProperty] private string ruleText = "";
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private string errorText = "";
    [ObservableProperty] private bool hasQuestion;
    [ObservableProperty] private bool hasOutcome;
    [ObservableProperty] private bool hasSource;
    [ObservableProperty] private bool hasStatus;
    [ObservableProperty] private bool hasError;
    [ObservableProperty] private bool hasRoute;
    [ObservableProperty] private bool canGoBack;

    // Представление дерева использует ту же проверенную модель и тот же протокол, что и консультация.
    internal CourseworkKnowledge? Tree => engine?.Knowledge;
    internal CourseworkRun? Session => run;

    public CourseworkViewModel() => Refresh();

    internal void Revise(int index) {
        if (IsStand || index < 0 || index >= Route.Length) return;
        answers.RemoveRange(index, answers.Count - index);
        exampleEdited = exampleId is not null;
        Refresh();
    }

    public bool LoadExample(string caseId) {
        try {
            engine ??= CourseworkEngine.LoadDefault();
            var catalog = CourseworkScenarios.Load(engine, $"учебный пример {caseId}");
            if (!catalog.TryGetValue(caseId, out CourseworkScenario? example)) {
                ShowError($"Учебный пример {caseId} не найден.");
                return false;
            }

            // Сохраняем текущий сеанс, пока новый пример не прошёл проверку.
            CourseworkRun result = example.Evaluate(engine);
            IsStand = false;
            Selection = null;
            answers.Clear();
            answers.AddRange(example.Answers);
            exampleId = caseId;
            exampleEdited = false;
            Refresh(result);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or KeyNotFoundException or InvalidOperationException or InvalidDataException or ArgumentException) {
            ShowError($"Учебный пример не загружен. {error.Message}");
        }

        return false;
    }

    public void Answer(string slot, string? value) {
        if (IsStand || run?.Question?.Id != slot) return;
        // Неизвестный ответ оставляет вопрос открытым. Следующий ответ заменяет его.
        if (answers.Count > 0 && answers[^1].Slot == slot && answers[^1].Value is null) {
            answers.RemoveAt(answers.Count - 1);
        }

        answers.Add(new CourseworkAnswer(slot, value));
        exampleEdited = exampleId is not null;
        Refresh();
    }

    [RelayCommand]
    private void OpenExample(string? id) {
        if (id is not null) LoadExample(id);
    }

    [RelayCommand]
    private void ChooseUnknown() {
        if (run?.Question is { } question) Answer(question.Id, null);
    }

    [RelayCommand]
    private void Back() {
        if (!CanGoBack) return;
        if (answers[^1].Value is null) answers.RemoveAt(answers.Count - 1);
        answers.RemoveAt(answers.Count - 1);
        exampleEdited = exampleId is not null;
        Refresh();
    }

    [RelayCommand]
    private void Reset() {
        IsStand = false;
        Selection = null;
        answers.Clear();
        exampleId = null;
        exampleEdited = false;
        Refresh();
    }

    private void Refresh(CourseworkRun? exampleResult = null) {
        ShowError("");
        try {
            engine ??= CourseworkEngine.LoadDefault();
            run = IsStand ? Selection?.Run : exampleResult ?? engine.Run(answers);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or InvalidOperationException) {
            run = null;
            ShowError($"Дерево диагностики недоступно. {error.Message}");
        }

        ModeText = IsStand ? Selection?.Source ?? "Со стенда" : exampleId is null ? "Ручной ввод"
            : exampleEdited ? $"Учебный пример {exampleId}, ответы изменены"
            : $"Учебный пример {exampleId}";
        CanGoBack = !IsStand && answers.Any(answer => answer.Value is not null);
        HasQuestion = !IsStand && run?.Question is not null;
        if (!IsStand && run?.Question is { } question) {
            QuestionText = question.Question;
            QuestionDetail = $"{question.Frame}  /  {question.Id}";
            Choices = question.Options.Select(option => new CourseworkChoice(question.Id, option.Value, option.Label)).ToArray();
        }
        else {
            QuestionText = "";
            QuestionDetail = "";
            Choices = [];
        }

        HasOutcome = run?.Outcome is not null;
        if (run?.Outcome is { } outcome) {
            OutcomeTitle = $"{outcome.Id} — {outcome.Title}";
            OutcomeAction = outcome.Action;
            OutcomeWhy = outcome.Why;
            OutcomeSource = outcome.Source ?? "";
            RuleText = string.IsNullOrWhiteSpace(run.RuleId) ? ""
                : $"Правило {run.RuleId} · {OutcomeKindCaption(outcome.Kind)}";
        }
        else {
            OutcomeTitle = OutcomeAction = OutcomeWhy = OutcomeSource = RuleText = "";
        }

        HasSource = !string.IsNullOrWhiteSpace(OutcomeSource);
        bool showStatus = run?.Status is CourseworkStatus.Invalid or CourseworkStatus.Conflict
            || (!IsStand && answers.Count > 0 && answers[^1].Value is null);
        StatusText = showStatus ? run?.Message ?? "" : "";
        HasStatus = !string.IsNullOrWhiteSpace(StatusText);
        Route = run?.Steps.Select((step, index) => new CourseworkRouteRow(
            (index + 1).ToString(), step.Question, step.Label, $"{step.Frame} / {step.Slot} = {step.Value}")).ToArray() ?? [];
        HasRoute = Route.Length > 0;
        OnPropertyChanged(nameof(Session));
    }

    private void ShowError(string message) {
        ErrorText = message;
        HasError = message.Length > 0;
    }

    internal static string OutcomeKindCaption(string kind) => kind switch {
        "recommendation" => "рекомендация",
        "clarification" => "уточнение",
        "refusal" => "отказ",
        "conflict" => "противоречие",
        _ => kind
    };
}
