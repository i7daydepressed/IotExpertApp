using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using IotExpertApp.Models.Knowledge;
using IotExpertApp.Services.Knowledge;

namespace IotExpertApp.Services.Coursework;

public sealed record CourseworkAnswer(string Slot, string? Value, string Origin = "ручной ввод");
public sealed record CourseworkOption(string Value, string Label, string Next);
public sealed record CourseworkNode(string Id, string Frame, string Question, ImmutableArray<CourseworkOption> Options);
public sealed record CourseworkLeaf(string Id, string Kind, string Title, string Action, string Why, string? Source);
public sealed record CourseworkStep(string Slot, string Frame, string Question, string Value, string Label);
public enum CourseworkStatus { Waiting, Completed, Invalid, Conflict }
public sealed record CourseworkRun(CourseworkStatus Status, CourseworkNode? Question, CourseworkLeaf? Outcome,
    ImmutableArray<CourseworkStep> Steps, string? RuleId, string Message);

public sealed class CourseworkEngine {
    private readonly CourseworkKnowledge knowledge;
    private readonly InferenceService inference = new InferenceService();

    internal CourseworkKnowledge Knowledge => knowledge;
    internal IEnumerable<string> LeafIds => knowledge.Leaves.Keys;

    private CourseworkEngine(CourseworkKnowledge knowledge) => this.knowledge = knowledge;

    public static CourseworkEngine Load(string path) => new CourseworkEngine(CourseworkKnowledge.Load(path));

    public static CourseworkEngine LoadDefault() =>
        Load(Path.Combine(AppContext.BaseDirectory, "Knowledge", "esp32-coursework-tree.json"));

    /// <summary>
    /// Проверяет весь набор ответов. Доказательством служат только факты на выбранном пути.
    /// Неизвестное значение не противоречит известному. Разные известные значения одного слота дают конфликт.
    /// </summary>
    public CourseworkRun Run(IEnumerable<CourseworkAnswer> answers) {
        ArgumentNullException.ThrowIfNull(answers);
        Dictionary<string, InputFact> supplied = new(StringComparer.Ordinal);
        string? conflictingSlot = null;
        foreach (CourseworkAnswer answer in answers) {
            if (answer is null || string.IsNullOrWhiteSpace(answer.Slot))
                return InputError(CourseworkStatus.Invalid, "У ответа отсутствует слот.");
            if (!knowledge.Nodes.TryGetValue(answer.Slot, out CourseworkNode? node))
                return InputError(CourseworkStatus.Invalid, $"Неизвестный слот «{answer.Slot}».");
            if (string.IsNullOrWhiteSpace(answer.Origin))
                return InputError(CourseworkStatus.Invalid, $"У ответа «{node.Id}» отсутствует источник.");
            if (answer.Value is null) continue;
            if (!node.Options.Any(option => option.Value == answer.Value))
                return InputError(CourseworkStatus.Invalid, $"Ответ «{answer.Value}» вне допустимых значений слота «{node.Id}».");
            InputFact fact = new InputFact(node.Id, new KnowledgeValue(FactType.Enum, answer.Value), answer.Origin);
            if (!supplied.TryAdd(node.Id, fact) && supplied[node.Id].Value != fact.Value)
                conflictingSlot ??= node.Id;
        }
        if (conflictingSlot is not null)
            return InputError(CourseworkStatus.Conflict, $"Для слота «{conflictingSlot}» переданы разные известные значения.");

        ImmutableArray<CourseworkStep>.Builder steps = ImmutableArray.CreateBuilder<CourseworkStep>();
        ImmutableDictionary<string, InputFact>.Builder pathFacts = ImmutableDictionary.CreateBuilder<string, InputFact>(StringComparer.Ordinal);
        string next = knowledge.Root;
        while (knowledge.Nodes.TryGetValue(next, out CourseworkNode? node)) {
            if (!supplied.TryGetValue(node.Id, out InputFact? fact))
                return new CourseworkRun(CourseworkStatus.Waiting, node, null, steps.ToImmutable(), null,
                    "Нужен подтвержденный ответ на текущий вопрос.");
            CourseworkOption option = node.Options.First(item => item.Value == fact.Value!.Canonical);
            steps.Add(new CourseworkStep(node.Id, node.Frame, node.Question, option.Value, option.Label));
            pathFacts.Add(node.Id, fact);
            next = option.Next;
        }

        // Вывод проверяет полное условие продукции. Экран показывает лист только после совпадения с доказанным исходом.
        InferenceResult result = inference.Run(knowledge.ProductionBase, pathFacts.ToImmutable());
        ImmutableArray<CourseworkStep> trace = steps.ToImmutable();
        if (result.Status == InferenceStatus.Conflict)
            return new CourseworkRun(CourseworkStatus.Conflict, null, null, trace, null,
                "Продукции дали противоречивые исходы.");
        if (result.Status != InferenceStatus.Success
            || !result.Facts.TryGetValue(CourseworkKnowledge.OutcomeFactId, out ProvenFact? outcome)
            || outcome.Value.Canonical != next
            || result.Steps.Length != 1
            || result.Steps[0].RuleId != next)
            return new CourseworkRun(CourseworkStatus.Invalid, null, null, trace, null,
                "Доказанный исход не совпал с выбранным путем.");

        CourseworkLeaf leaf = knowledge.Leaves[outcome.Value.Canonical];
        string ruleId = result.Steps[0].RuleId;
        return new CourseworkRun(CourseworkStatus.Completed, null, leaf, trace, ruleId,
            $"Исход подтвержден правилом {ruleId}.");
    }

    private static CourseworkRun InputError(CourseworkStatus status, string message) =>
        new CourseworkRun(status, null, null, ImmutableArray<CourseworkStep>.Empty, null, message);
}
