using System;
using System.Collections.Immutable;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using IotExpertApp.Models.Knowledge;
using IotExpertApp.Services.Chat;
using IotExpertApp.Services.Knowledge;
using IotExpertApp.ViewModels;

namespace IotExpertApp.ConsoleUI;

public static class DiagnosticChatTextChecks {
    public static void Run() {
        KnowledgeBase knowledge = new KnowledgeBaseService().Load(
            Path.Combine(AppContext.BaseDirectory, "Knowledge", "lr1-strategies.json"));
        ImmutableArray<StandChatReading> readings = ImmutableArray.Create(
            new StandChatReading("dht11", "DHT11", "error"),
            new StandChatReading("oled", "OLED", "ok"));
        StandChatSnapshot degraded = new StandChatSnapshot(7654321, "live", 400,
            "Ограниченная работа с отложенным обслуживанием", "Показывать доступные данные.", "A2", readings, null) {
            Modules = readings.Add(new StandChatReading("microsd", "microSD", "unknown"))
        };

        DiagnosticChatSession chat = new DiagnosticChatSession(knowledge);
        string message = chat.MessageForModel("Какие модули у стенда?", degraded);
        Check(Contains(message, "Какие модули у стенда?") && Contains(message, "DHT11") && Contains(message, "microSD"),
            "текущий вопрос и модули вне оценки попадают в запрос");
        Check(!Contains(message, "ContextId") && !Contains(message, "7654321"),
            "в запросе отсутствует локальный идентификатор подключения");

        string generated = chat.Reply(
            """{"action":"stand_status","text":"Новая попытка чтения DHT11 завершилась ошибкой."}""",
            degraded, "Что не так со стендом?");
        Check(Contains(generated, "Новая попытка чтения DHT11 завершилась ошибкой.")
            && Contains(generated, "A2") && chat.Consultation.Answers.IsEmpty,
            "ответ модели доходит до оператора вместе с оценкой приложения и сохраняет ручные ответы");

        StandChatSnapshot healthy = degraded with {
            Outcome = "A1",
            Readings = readings.SetItem(0, readings[0] with { Status = "ok" })
        };
        CheckPlainConversationAsync(healthy).GetAwaiter().GetResult();
        chat.Reply("""{"action":"stand_summary","text":"Обязательные источники отвечают."}""", healthy);
        string comparison = chat.MessageForModel("Что изменилось?", degraded);
        Check(Contains(comparison, "previous_outcome") && Contains(comparison, "A1")
            && Contains(comparison, "changed_readings") && Contains(comparison, "ошибка чтения"),
            "краткая оценка создаёт снимок для следующего сравнения");
        string conflicting = chat.Reply("""{"action":"stand_status","text":"Стенд в штатном режиме A1."}""",
            degraded, "Что не так со стендом?");
        Check(Contains(conflicting, "A2") && !Contains(conflicting, "Стенд в штатном режиме A1."),
            "противоречащий приложению код заменяется локальной оценкой");

        string offTopic = chat.Reply("""{"action":"off_topic","text":"Советую посмотреть фильм."}""",
            degraded, "посоветуй фильм");
        Check(Contains(offTopic, "Вернёмся") && Contains(offTopic, "посмотреть фильм")
            && !Contains(offTopic, degraded.Recommendation!),
            "краткий ответ модели на посторонний вопрос сопровождается возвратом без повтора всей сводки");

        string generatedModules = chat.Reply(
            """{"action":"stand_modules","text":"У стенда есть датчик DHT11, экран OLED и модуль microSD."}""",
            degraded, "Какие модули у стенда?");
        Check(Contains(generatedModules, "датчик DHT11, экран OLED и модуль microSD") && !Contains(generatedModules, "A2"),
            "ответ о составе стенда сохраняет текст модели без посторонней оценки");
        string modulesFallback = chat.Reply("""{"action":"stand_modules"}""", degraded, "Какие модули у стенда?");
        Check(Contains(modulesFallback, "OLED") && Contains(modulesFallback, "microSD"),
            "при отсутствии текста приложение перечисляет модули из снимка");

        foreach (string response in new[] {
            """{"action":"stand_status"}""",
            """{"action":"stand_status","text":"   "}""",
            """{"action":"stand_status","text":["Другой формат"]}"""
        }) {
            string fallback = chat.Reply(response, degraded, "Что не так со стендом?");
            Check(Contains(fallback, "A2") && Contains(fallback, "DHT11") && Contains(fallback, "ошибка чтения"),
                "отсутствующий или некорректный текст заменяется расчётной сводкой");
        }

        const string fabricated = "Непроверенный вывод модели.";
        const string manualAnswer = """{"action":"answer","fact_id":"V1","value":"false","text":"Непроверенный вывод модели."}""";
        string inactive = chat.Reply(manualAnswer, degraded, "Вроде нет");
        Check(chat.Consultation.Answers.IsEmpty && !Contains(inactive, fabricated),
            "действие answer вне ручного опроса не записывает факт и не показывает текст модели");
        chat.TryReplyLocally("Начнём ручную консультацию.");
        string misc = chat.Reply(manualAnswer, degraded, "какой сейчас год");
        Check(chat.Consultation.Answers.IsEmpty && Contains(misc, "Вернёмся") && Contains(misc, "профиль определен?"),
            "посторонний вопрос без знака вопроса не записывается даже при ошибочном answer");
        string active = chat.Reply(manualAnswer, degraded, "Нет, профиль не определён.");
        Check(chat.Consultation.Answers.TryGetValue("V1", out InputFact? answer) && answer.Value?.Canonical == "false"
            && Contains(active, "NO_PROFILE") && !Contains(active, fabricated),
            "в ручном опросе показывает вывод приложения после проверенного ввода");

        Console.WriteLine("ЛР6: текст модели, связь с расчётной оценкой, каталог модулей, резервные ответы и граница ручного опроса проверены");
    }

    private static async Task CheckPlainConversationAsync(StandChatSnapshot snapshot) {
        const string answer = "A1 описывает достаточность данных обязательных источников. Статус microSD показан отдельно.";
        using ConversationHandler transport = new ConversationHandler(answer);
        using HttpClient http = new HttpClient(transport, disposeHandler: false);
        DiagnosticChatViewModel viewModel = new DiagnosticChatViewModel(new GigaChatClient(http, () => "test-key"), () => snapshot) {
            Draft = "Почему при неподтверждённых данных A1?"
        };
        await viewModel.SendCommand.ExecuteAsync(null);
        Check(viewModel.Messages[^1].Text == answer && transport.ChatRequests == 1,
            "обычный диалог показывает текст GigaChat одним запросом");
    }

    private sealed class ConversationHandler(string answer) : HttpMessageHandler {
        public int ChatRequests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            if (request.RequestUri?.AbsolutePath.EndsWith("/oauth", StringComparison.Ordinal) == true)
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = JsonContent.Create(new { access_token = "test-token", expires_at = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds() })
                };

            ChatRequests++;
            using JsonDocument outer = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            JsonElement messages = outer.RootElement.GetProperty("messages");
            Check(Contains(messages[0].GetProperty("content").GetString()!, "обычным текстом"),
                "промпт обычного диалога запрашивает обычный текст");
            using JsonDocument last = JsonDocument.Parse(messages[messages.GetArrayLength() - 1].GetProperty("content").GetString()!);
            JsonElement stand = last.RootElement.GetProperty("stand");
            Check(stand.GetProperty("outcome").GetString() == "A1"
                && Contains(stand.GetProperty("assessment_basis").GetString()!, "обязательные источники"),
                "модель видит фактический расчёт и границы оценки");
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = answer } } } })
            };
        }
    }

    private static bool Contains(string value, string fragment) => value.Contains(fragment, StringComparison.Ordinal);

    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException("ЛР6, текст ответа: " + message);
    }
}
