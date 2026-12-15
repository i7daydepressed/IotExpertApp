using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using IotExpertApp.Services.Coursework;
using IotExpertApp.Services.Knowledge;

namespace IotExpertApp.ConsoleUI;

internal static class CourseworkConsole {
    public static int Run(string[] args) {
        try {
            if (args.Length == 1 && args[0] == "--coursework-test")
                return CourseworkChecks.Run();
            if (args.Length != 2 || args[0] is not ("--coursework" or "--coursework-case")
                || string.IsNullOrWhiteSpace(args[1])) {
                Console.Error.WriteLine("Использование: --coursework <файл JSON> | --coursework-case <ID> | --coursework-test");
                return 2;
            }

            CourseworkEngine engine = CourseworkEngine.LoadDefault();
            const string fixtureOrigin = "учебный сценарий";
            if (args[0] == "--coursework-case") {
                var catalog = CourseworkScenarios.Load(engine, fixtureOrigin);
                if (!catalog.TryGetValue(args[1], out CourseworkScenario? example)) {
                    Console.Error.WriteLine($"Сценарий {args[1]} не найден.");
                    return 2;
                }
                return Print(example.Evaluate(engine), fixtureOrigin);
            }

            using JsonDocument input = KnowledgeJson.Parse(KnowledgeJson.ReadBounded(args[1]));
            const string manualOrigin = "ручной ввод из файла";
            return Print(engine.Run(CourseworkScenarios.ReadAnswers(input.RootElement, manualOrigin)), manualOrigin);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException) {
            Console.Error.WriteLine("Курсовая: " + exception.Message);
            return 2;
        }
    }

    private static int Print(CourseworkRun run, string origin) {
        Console.WriteLine("Курсовая — диагностика учебного профиля ESP32");
        Console.WriteLine("Происхождение: " + origin + ". UART не используется.");
        foreach (CourseworkStep step in run.Steps)
            Console.WriteLine($"  {step.Slot}={step.Value} — {step.Label}");

        if (run.Outcome is not CourseworkLeaf outcome) {
            Console.WriteLine(run.Message);
            if (run.Question is CourseworkNode question) {
                Console.WriteLine($"Вопрос {question.Id}: {question.Question}");
                foreach (CourseworkOption option in question.Options)
                    Console.WriteLine($"  {option.Value} — {option.Label}");
            }
            return run.Status == CourseworkStatus.Conflict ? 3 : 2;
        }

        string heading = outcome.Kind switch {
            "recommendation" => "Рекомендация",
            "clarification" => "Уточнение",
            "conflict" => "Противоречие",
            _ => "Отказ"
        };
        Console.WriteLine($"{heading}: {outcome.Id} — {outcome.Title}");
        Console.WriteLine("Правило: " + run.RuleId);
        Console.WriteLine("Действие: " + outcome.Action);
        Console.WriteLine("Основание: " + outcome.Why);
        if (outcome.Source is string source) Console.WriteLine("Источник признака: " + source);
        return outcome.Kind == "conflict" ? 3 : 0;
    }
}
