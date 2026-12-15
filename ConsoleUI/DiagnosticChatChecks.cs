using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using IotExpertApp.Models.Knowledge;
using IotExpertApp.Services.Chat;
using IotExpertApp.Services.Consultation;
using IotExpertApp.Services.Knowledge;

namespace IotExpertApp.ConsoleUI;

public static class DiagnosticChatChecks {
    public static void Run() {
        CheckAuthorizationKeyFile();
        KnowledgeBase knowledge = new KnowledgeBaseService().Load(Path.Combine(AppContext.BaseDirectory, "Knowledge", "lr1-strategies.json"));
        using JsonDocument scenarios = KnowledgeJson.Parse(KnowledgeJson.ReadBounded(
            Path.Combine(AppContext.BaseDirectory, "Scenarios", "lr1-cases.json")));
        JsonElement scenario = scenarios.RootElement.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "T-04");
        ImmutableDictionary<string, InputFact> input = new InputFactService().Parse(
            Encoding.UTF8.GetBytes(scenario.GetProperty("input").GetRawText()), knowledge);
        ConsultationService manual = new ConsultationService(knowledge);
        DiagnosticChatSession chat = new DiagnosticChatSession(knowledge);
        Check(chat.TryReplyLocally("Начнём ручную консультацию.") == chat.CurrentPrompt(),
            "ручная консультация начинается по просьбе оператора");
        string lastReply = "";
        bool checkedInterruption = false;

        while (manual.NextQuestion is FactDefinition question) {
            Check(chat.Consultation.NextQuestion?.Id == question.Id, "чат и ручной сеанс задают один и тот же вопрос");
            if (question.Id == "V6") {
                CheckUnchanged(chat, question, """{"action":"clarify"}""", "неоднозначный ответ");
                CheckUnchanged(chat, question, """{"action":"off_topic"}""", "возврат к вопросу после ухода от темы");
                CheckUnchanged(chat, question, """{"action":"answer","fact_id":"outcome","value":"A1"}""", "подмена вывода");
                CheckUnchanged(chat, question, """{"action":"answer","fact_id":"V6","value":"вроде разрешено"}""", "значение вне допустимых вариантов");
                CheckUnchanged(chat, question, """{"action":"answer","fact_id":"V6","value":" НЕ ЗНАЮ "}""", "неизвестный ответ не пропускает вопрос");
                CheckUnchanged(chat, question, """{"action":""", "некорректный ответ модели");
                checkedInterruption = true;
            }

            string value = input[question.Id].Value!.Canonical;
            Check(manual.TryAnswer(question.Id, value, out _, canonicalEnum: true), "штатный ответ ручной консультации");
            lastReply = chat.Reply(JsonSerializer.Serialize(new { action = "answer", fact_id = question.Id, value }));
            Check(chat.Consultation.Answers.TryGetValue(question.Id, out InputFact? answer)
                && answer.Value == manual.Answers[question.Id].Value, "штатный ответ применен к тому же факту");
        }

        string expectedOutcome = scenario.GetProperty("expected_outcome").GetString()!;
        Check(checkedInterruption, "пройдена проверка разрешения ограниченного режима");
        Check(chat.Consultation.Outcome?.Value == expectedOutcome && manual.Outcome?.Value == expectedOutcome
            && lastReply.Contains(expectedOutcome, StringComparison.Ordinal), "T-04: чат показывает рассчитанный исход");
        string[] rules = chat.Consultation.Result.Steps.Select(step => step.RuleId).ToArray();
        Check(rules.SequenceEqual(manual.Result.Steps.Select(step => step.RuleId))
            && scenario.GetProperty("expected_rules").EnumerateArray().All(rule => rules.Contains(rule.GetString()!)),
            "T-04: чат использует те же правила, что и ручная консультация");
        Console.WriteLine("ЛР6: T-04 пройден через чат с имитацией ответов модели, проверены уточнение и возврат к вопросу");
    }

    private static void CheckAuthorizationKeyFile() {
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("iotexpert-dotenv-");
        string path = Path.Combine(temporary.FullName, ".env");
        try {
            Check(GigaChatClient.ReadAuthorizationKey(path, null) is null, "отсутствующий .env");
            string userFile = Path.Combine(temporary.FullName, "settings.env");
            File.WriteAllText(userFile, "GIGACHAT_AUTH_KEY=user");
            Check(GigaChatClient.ReadConfiguredKey(path, userFile, null) == "user", "запуск вне проекта");
            Check(GigaChatClient.ReadConfiguredKey(path, null, null) is null, "нет пользовательского файла");
            File.WriteAllText(path, "GIGACHAT_AUTH_KEY=");
            Check(GigaChatClient.ReadAuthorizationKey(path, null) is null, "пустой ключ из .env");
            Check(GigaChatClient.ReadConfiguredKey(path, userFile, null) is null, "пустой локальный .env имеет приоритет");
            File.WriteAllText(path, "GIGACHAT_AUTH_KEY=project");
            Check(GigaChatClient.ReadConfiguredKey(path, userFile, null) == "project", "локальный файл имеет приоритет");
            Check(GigaChatClient.ReadConfiguredKey(path, userFile, "process") == "process", "переменная имеет приоритет");
            File.WriteAllLines(path, new[] { "# пример", "GIGACHAT_AUTH_KEY_OTHER=ignored", "GIGACHAT_AUTH_KEY = 'Zml4dHVyZQ=='" });
            Check(GigaChatClient.ReadAuthorizationKey(path, null) == "Zml4dHVyZQ==", "ключ из .env с Base64 padding");
            Check(GigaChatClient.ReadAuthorizationKey(path, "cHJvY2Vzcw==") == "cHJvY2Vzcw==", "приоритет окружения процесса");
        }
        finally {
            temporary.Delete(recursive: true);
        }
    }

    private static void CheckUnchanged(DiagnosticChatSession chat, FactDefinition question, string modelResponse, string label) {
        ImmutableDictionary<string, InputFact> answers = chat.Consultation.Answers;
        string reply = chat.Reply(modelResponse);
        Check(chat.Consultation.Answers.SequenceEqual(answers)
            && chat.Consultation.NextQuestion?.Id == question.Id
            && reply.Contains(question.Question!, StringComparison.Ordinal), label + ": факты сохранены и вопрос повторен");
    }

    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException("ЛР6: " + message);
    }
}
