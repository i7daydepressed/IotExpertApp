using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using IotExpertApp.Models.Checks;
using IotExpertApp.Models.Live;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Chat;
using IotExpertApp.Services.Live;
using IotExpertApp.Services.Telemetry;

namespace IotExpertApp.ConsoleUI;

public static class DiagnosticChatUptimeChecks {
    public static void Run() {
        const ulong uptimeMs = 7_384_000;
        const string unknownDetail = "synthetic-private-detail";
        const string origin = "synthetic-uptime-source";
        DeviceProfile profile = new DeviceProfileService().Load(DeviceProfileService.BundledPath);
        Check(new TelemetryParser().TryParse(ReceiverChecks.CreateSyntheticPacket(), out TelemetryPacket? parsed,
            out string error), error);
        TelemetryPacket packet = parsed! with {
            DeviceId = profile.DeviceId,
            UptimeMs = uptimeMs,
            Observations = parsed!.Observations
                .Select(item => item with {
                    LastAttemptMs = uptimeMs,
                    LastSuccessMs = item.LastSuccessMs.HasValue ? uptimeMs : null
                })
                .Select(item => item.SourceId switch {
                    "dht11" => item with { Status = "error", ErrorDetail = unknownDetail, ConsecutiveErrors = 1 },
                    "microsd" => item with { Status = "error", ErrorDetail = "sd_mount", ConsecutiveErrors = 1 },
                    _ => item
                })
                .ToImmutableArray()
        };
        ReceiverState live = new ReceiverState("приём данных", origin, 1, 0, 0, 0, 0, 0, 0, "",
            new ReceivedSnapshot(packet, new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero), origin),
            0, true, false, false, "", "") { IsSerial = true, ContextId = 7654321 };
        LiveAssessmentService assessor = new LiveAssessmentService();
        ImmutableArray<GuidedCheckResult> noChecks = ImmutableArray<GuidedCheckResult>.Empty;
        TimeSpan freshAge = TimeSpan.FromMilliseconds(400);

        StandChatSnapshot Capture(ReceiverState state, TimeSpan age) =>
            StandChatSnapshot.Capture(state, assessor.Assess(profile, state, age, checks: noChecks), noChecks, age, profile);

        StandChatSnapshot fresh = Capture(live, freshAge);
        StandChatSnapshot stale = Capture(live, TimeSpan.FromMilliseconds(profile.PacketTimeoutMs + 1));
        StandChatSnapshot stopped = Capture(live with { Running = false }, freshAge);
        StandChatSnapshot replay = Capture(live with { IsSerial = false, Running = false, Completed = true }, freshAge);
        Check(fresh.UptimeMs == uptimeMs && replay.UptimeMs == uptimeMs && stale.UptimeMs is null && stopped.UptimeMs is null,
            "время с запуска платы берётся из свежего или архивного пакета, старое значение не переносится");
        Check(Contains(fresh.Modules.Single(module => module.Source == "pir").Detail, "питание")
            && Contains(fresh.Modules.Single(module => module.Source == "microsd").Detail, "монтирован")
            && stale.Modules.All(module => module.Detail is null) && stopped.Modules.All(module => module.Detail is null),
            "распознанные замечания доступны только в доверенном снимке");

        DiagnosticChatSession chat = new DiagnosticChatSession(profile.StrategyKnowledge);
        string request = chat.MessageForModel("Сколько времени отработала плата?", fresh);
        using JsonDocument document = JsonDocument.Parse(request);
        Check(document.RootElement.GetProperty("stand").GetProperty("uptime_ms").GetUInt64() == uptimeMs,
            "в контекст модели входит время с загрузки платы в миллисекундах");
        Check(!Contains(request, packet.DeviceId) && !Contains(request, packet.BootId) && !Contains(request, origin)
            && !Contains(request, "7654321") && !Contains(request, unknownDetail),
            "в контекст не попадают идентификаторы, путь источника и произвольные ошибки из пакета");

        const string uptimeAction = """{"action":"stand_uptime"}""";
        string uptime = chat.Reply(uptimeAction, fresh, "сколько времени работает стенд?");
        Check(Contains(uptime, "2 ч 3 мин 4 с") && !Contains(uptime, "Вернёмся"),
            "вопрос о времени работы получает рассчитанную длительность");
        string archiveUptime = chat.Reply(uptimeAction, replay, "как долго плата работала к этому кадру?");
        Check(Contains(archiveUptime, "запис") && Contains(archiveUptime, "2 ч 3 мин 4 с"),
            "длительность из записи помечается как архивная");
        string unavailable = chat.Reply(uptimeAction, stale, "сколько плата работает?");
        Check(Contains(unavailable, "время работы") && !Contains(unavailable, "2 ч 3 мин 4 с"),
            "при отсутствии свежего пакета ответ не повторяет старую длительность");

        string diagnosis = chat.Reply("""{"action":"stand_diagnosis"}""", fresh, "диагностику выполни");
        Check(Contains(diagnosis, "DHT11") && Contains(diagnosis, "ошибка чтения")
            && Contains(diagnosis, "PIR") && Contains(diagnosis, "питание")
            && Contains(diagnosis, "microSD") && Contains(diagnosis, "монтирован") && Contains(diagnosis, "A2"),
            "диагностика показывает наблюдаемые проблемы и оценку профиля");
        string computerTime = document.RootElement.GetProperty("computer_time").GetString()!;
        string clockQuestion = chat.Reply("""{"action":"local_time","text":"Не проверенная формулировка."}""", fresh, "сколько сейчас времени?");
        Check(Contains(clockQuestion, "Вернёмся") && Contains(clockQuestion, computerTime) && Contains(clockQuestion, "по часам компьютера")
            && !Contains(clockQuestion, "2 ч 3 мин 4 с"),
            "вопрос о времени суток использует часы компьютера из того же запроса и возвращает к стенду");

        const string suggestedCheck = "Начнём с PIR. Можно посмотреть, что известно о его питании.";
        chat.Reply("""{"action":"stand_modules","text":"В стенде есть PIR и microSD."}""", fresh, "каков состав стенда?");
        string followUp = chat.Reply(
            """{"action":"stand_reply","text":"Начнём с PIR. Можно посмотреть, что известно о его питании."}""",
            fresh, "не знаю");
        Check(Contains(followUp, suggestedCheck) && chat.Consultation.Answers.IsEmpty,
            "модель может предложить следующий шаг вместо повтора вопроса о выборе модуля");
        chat.Reply("""{"action":"stand_modules"}""", fresh, "состав");
        string mistakenRepeat = chat.Reply("""{"action":"stand_modules","text":"Прежний список."}""", fresh, "не знаю");
        Check(Contains(mistakenRepeat, "начать") && !Contains(mistakenRepeat, "Прежний список"),
            "при сомнении вместо повторного списка предлагается модуль для проверки");

        Console.WriteLine("ЛР6: время работы платы, замечания диагностики и произвольная реплика проверены на синтетических данных");
    }

    private static bool Contains(string? value, string fragment) =>
        value?.Contains(fragment, StringComparison.OrdinalIgnoreCase) == true;

    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException("ЛР6, время работы и диагностика: " + message);
    }
}
