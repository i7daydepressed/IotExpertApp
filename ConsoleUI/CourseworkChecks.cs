using System;
using System.Collections.Generic;
using System.Linq;
using IotExpertApp.Services.Coursework;

namespace IotExpertApp.ConsoleUI;

internal static class CourseworkChecks {
    public static int Run() {
        CourseworkEngine engine = CourseworkEngine.LoadDefault();
        var catalog = CourseworkScenarios.Load(engine, "учебный сценарий");
        // Если одновременно переименовать лист и его сценарий, их взаимная сверка не заметит изменения ID.
        var expectedKinds = Enumerable.Range(1, 23).ToDictionary(n => $"CW-{n:00}", _ => "recommendation");
        expectedKinds.Add("OUT-01", "refusal");
        expectedKinds.Add("OUT-02", "clarification");
        expectedKinds.Add("OUT-03", "conflict");
        Require(catalog.Count == expectedKinds.Count && expectedKinds.Keys.All(catalog.ContainsKey),
            "ожидались ровно CW-01…CW-23 и OUT-01…OUT-03");
        HashSet<string> actions = new(StringComparer.Ordinal);

        foreach (CourseworkScenario example in catalog.Values) {
            string expected = example.Id;
            string kind = expectedKinds[expected];
            CourseworkAnswer[] answers = example.Answers;
            CourseworkRun run = example.Evaluate(engine);
            Require(run.Outcome?.Kind == kind && !string.IsNullOrWhiteSpace(run.Outcome.Why),
                expected + ": вид исхода и объяснение");
            Require(run.Steps.Select(step => (step.Slot, (string?)step.Value))
                .SequenceEqual(answers.Select(answer => (answer.Slot, answer.Value))), expected + ": путь и факты совпадают");
            Require(engine.Run(answers.Reverse()).RuleId == expected, expected + ": порядок фактов не влияет на итог");

            if (kind == "recommendation") {
                Require(run.Steps.Length == 5 && actions.Add(example.ExpectedAction),
                    expected + ": пять проверок и отдельная рекомендация");
                for (int count = 0; count < answers.Length; count++) {
                    CourseworkRun partial = engine.Run(answers.Take(count));
                    Require(partial.Status == CourseworkStatus.Waiting && partial.Outcome is null
                        && partial.Question?.Id == answers[count].Slot && partial.Steps.Length == count,
                        expected + ": частичный маршрут из " + count + " фактов");
                }
            }
            else Require(run.Steps.Length == (expected == "OUT-01" ? 1 : 2),
                expected + ": глубина служебного исхода");
            Console.WriteLine($"{expected}: {kind}, {run.Steps.Length} проверок, правило {run.RuleId}");
        }

        CourseworkAnswer[] dht = catalog["CW-08"].Answers;
        CourseworkRun unknown = engine.Run(dht.SkipLast(1).Append(new CourseworkAnswer("climate", null)));
        Require(unknown.Status == CourseworkStatus.Waiting && unknown.Question?.Id == "climate" && unknown.Outcome is null,
            "ответ «Не знаю» оставляет открытым текущий вопрос");
        Require(engine.Run(new[] { new CourseworkAnswer("profile", "wrong") }).Status == CourseworkStatus.Invalid,
            "ответ вне домена");
        Require(engine.Run(new[] { new CourseworkAnswer("irrelevant_key", "esp32") }).Status == CourseworkStatus.Invalid,
            "неизвестный слот");
        CourseworkRun conflict = engine.Run(dht.Append(new CourseworkAnswer("climate", "isolated")));
        Require(conflict.Status == CourseworkStatus.Conflict && conflict.Outcome is null,
            "противоречивые значения одного слота");
        StandCheckMappingChecks.Run(engine);
        StandObservationChecks.Run(engine);
        Console.WriteLine($"Итог: {catalog.Count}/{expectedKinds.Count} листьев; проверены частичные маршруты, неизвестность, неверный ввод и конфликт.");
        return 0;
    }

    private static void Require(bool condition, string expectation) {
        if (!condition) throw new InvalidOperationException("Проверка курсовой: " + expectation);
    }
}
