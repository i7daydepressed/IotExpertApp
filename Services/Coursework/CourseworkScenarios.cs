using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using IotExpertApp.Services.Knowledge;

namespace IotExpertApp.Services.Coursework;

internal sealed record CourseworkScenario(string Id, CourseworkAnswer[] Answers, string ExpectedKind, string ExpectedAction) {
    public CourseworkRun Evaluate(CourseworkEngine engine) {
        CourseworkRun run = engine.Run(Answers);
        KnowledgeJson.Require(run.Status == CourseworkStatus.Completed && run.Question is null
            && run.RuleId == Id && run.Outcome?.Id == Id, $"Сценарий {Id} не привёл к ожидаемому правилу.");
        KnowledgeJson.Require(run.Outcome?.Kind == ExpectedKind && run.Outcome.Action == ExpectedAction,
            $"Сценарий {Id}: вид исхода или действие расходится с деревом.");
        return run;
    }
}

internal static class CourseworkScenarios {
    // Консоль и кнопки примеров используют один каталог с одним сценарием на каждый лист.
    internal static Dictionary<string, CourseworkScenario> Load(CourseworkEngine engine, string origin) {
        string path = Path.Combine(AppContext.BaseDirectory, "Scenarios", "coursework-cases.json");
        using JsonDocument document = KnowledgeJson.Parse(KnowledgeJson.ReadBounded(path));
        JsonElement cases = document.RootElement.GetProperty("cases");
        KnowledgeJson.Require(cases.ValueKind == JsonValueKind.Array, "cases: нужен массив учебных сценариев.");
        var catalog = new Dictionary<string, CourseworkScenario>(StringComparer.Ordinal);
        foreach (JsonElement item in cases.EnumerateArray()) {
            string id = KnowledgeJson.Id(item.GetProperty("id"), "сценарий.id");
            string expected = KnowledgeJson.Id(item.GetProperty("expected"), id + ".expected");
            KnowledgeJson.Require(id == expected, $"Сценарий {id}: id не совпадает с expected ({expected}).");
            var scenario = new CourseworkScenario(id, ReadAnswers(item, origin),
                KnowledgeJson.Id(item.GetProperty("expectedKind"), id + ".expectedKind"),
                KnowledgeJson.Text(item.GetProperty("expectedAction"), id + ".expectedAction"));
            KnowledgeJson.Require(catalog.TryAdd(id, scenario), $"Повтор идентификатора сценария {id}.");
        }

        string[] missing = engine.LeafIds.Except(catalog.Keys).Order().ToArray();
        string[] extra = catalog.Keys.Except(engine.LeafIds).Order().ToArray();
        KnowledgeJson.Require(missing.Length == 0, "Нет сценариев для листьев: " + string.Join(", ", missing));
        KnowledgeJson.Require(extra.Length == 0, "В дереве нет листьев для сценариев: " + string.Join(", ", extra));
        return catalog;
    }

    internal static CourseworkAnswer[] ReadAnswers(JsonElement input, string origin) {
        KnowledgeJson.Require(input.ValueKind == JsonValueKind.Object, "Нужен объект с массивом answers.");
        KnowledgeJson.Require(input.TryGetProperty("answers", out JsonElement answers)
            && answers.ValueKind == JsonValueKind.Array, "answers: нужен массив фактов.");
        return answers.EnumerateArray().Select(item => {
            KnowledgeJson.Shape(item, "answers[]", new[] { "slot", "value" });
            string slot = KnowledgeJson.Id(item.GetProperty("slot"), "slot");
            JsonElement value = item.GetProperty("value");
            return new CourseworkAnswer(slot, value.ValueKind == JsonValueKind.Null ? null
                : KnowledgeJson.Id(value, "value"), origin);
        }).ToArray();
    }
}
