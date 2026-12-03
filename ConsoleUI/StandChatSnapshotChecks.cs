using System;
using System.Collections.Immutable;
using System.Linq;
using IotExpertApp.Models.Checks;
using IotExpertApp.Models.Live;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Chat;
using IotExpertApp.Services.Live;
using IotExpertApp.Services.Telemetry;

namespace IotExpertApp.ConsoleUI;

public static class StandChatSnapshotChecks {
    public static void Run(string syntheticJson) {
        DeviceProfile profile = new DeviceProfileService().Load(DeviceProfileService.BundledPath);
        Check(new TelemetryParser().TryParse(syntheticJson, out TelemetryPacket? parsed, out string error), error);
        TelemetryPacket healthy = parsed! with { DeviceId = profile.DeviceId };
        DateTimeOffset receivedAt = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        ReceiverState live = new ReceiverState("приём данных", "synthetic stand chat",
            1, 0, 0, 0, 0, 0, 0, "", new ReceivedSnapshot(healthy, receivedAt, "synthetic stand chat"),
            0, true, false, false, "", "") { IsSerial = true, ContextId = 41 };
        LiveAssessmentService service = new LiveAssessmentService();
        TimeSpan age = TimeSpan.FromMilliseconds(400);
        ImmutableArray<GuidedCheckResult> noChecks = ImmutableArray<GuidedCheckResult>.Empty;

        StandChatSnapshot Capture(ReceiverState state, TimeSpan packetAge, ImmutableArray<GuidedCheckResult> checks) =>
            StandChatSnapshot.Capture(state, service.Assess(profile, state, packetAge, checks: checks), checks, packetAge, profile);

        StandChatSnapshot online = Capture(live, age, noChecks);
        Check(online.Mode == "live" && online.AgeMs == 400 && online.Outcome == "A1"
            && online.Readings.Single(reading => reading.Source == "dht11").Status == "ok",
            "свежая телеметрия даёт чату A1 и успешное чтение DHT11");

        ulong failedAt = healthy.UptimeMs + 100;
        TelemetryPacket withError = healthy with {
            UptimeMs = failedAt,
            Observations = healthy.Observations.Select(item => item.SourceId == "dht11"
                ? item with { Status = "error", LastAttemptMs = failedAt, ConsecutiveErrors = 1, AttemptCount = 2 }
                : item).ToImmutableArray()
        };
        ReceiverState failed = live with {
            Snapshot = new ReceivedSnapshot(withError, receivedAt.AddMilliseconds(100), live.Origin)
        };
        StandChatSnapshot degraded = Capture(failed, age, noChecks);
        Check(degraded.Outcome == "A2" && degraded.Readings.Single(reading => reading.Source == "dht11").Status == "error"
            && degraded.Readings.Single(reading => reading.Source == "oled").Status == "ok",
            "свежая ошибка DHT11 доходит до чата и не скрывается прежним успехом");

        StandChatSnapshot stale = Capture(live, TimeSpan.FromMilliseconds(profile.PacketTimeoutMs + 1), noChecks);
        Check(stale.Readings.IsEmpty && stale.Outcome is null, "просроченный пакет не показывает старый A1 как текущий");
        StandChatSnapshot stopped = Capture(live with { Running = false }, age, noChecks);
        Check(stopped.Readings.IsEmpty && stopped.Outcome is null, "остановка приёма исключает старые показания из текущей оценки");
        StandChatSnapshot replay = Capture(live with { IsSerial = false, Running = false, Completed = true }, age, noChecks);
        Check(replay.Mode == "replay" && replay.AgeMs is null && replay.Outcome == "A1",
            "завершённая запись остаётся архивом и не получает возраст живого пакета");

        GuidedCheckResult awaiting = new GuidedCheckResult(healthy.DeviceId, healthy.BootId, healthy.FirmwareVersion,
            healthy.ConfigVersion, 27, "oled", "display_hold", live.Origin, 2, 30, null, profile.ModuleKnowledge,
            "answer", "pending", TimeSpan.Zero, TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(30), null, null, false, null) {
            ContextId = live.ContextId
        };
        StandChatSnapshot active = Capture(live, age, ImmutableArray.Create(awaiting));
        Check(active.Check is { Phase: "answer", Question: not null } && active.Check.Name.Contains("OLED", StringComparison.OrdinalIgnoreCase),
            "текущая проверка OLED передаёт стадию и вопрос оператору");
        Check(Capture(live with { ContextId = live.ContextId + 1 }, age, ImmutableArray.Create(awaiting)).Check is null,
            "проверка предыдущего подключения не попадает в контекст чата");

        DiagnosticChatSession chat = new DiagnosticChatSession(profile.StrategyKnowledge);
        const string badAnswer = """{"action":"answer","fact_id":"V1","value":"false"}""";
        ReceiverState disconnected = live with { Running = false, Snapshot = null };
        StandChatSnapshot notLoaded = StandChatSnapshot.Capture(disconnected, null, noChecks, TimeSpan.Zero, null);
        const string profileAction = """{"action":"stand_profile"}""";
        const string dataAction = """{"action":"stand_data"}""";
        const string summaryAction = """{"action":"stand_summary"}""";
        Check(chat.Reply(profileAction, notLoaded, "профиль есть?").Contains("пока не загружен", StringComparison.Ordinal)
            && chat.Consultation.Answers.IsEmpty, "вопрос о профиле до подключения не заполняет V1");
        chat.Reply(badAnswer, notLoaded, "у нас уже есть профиль?");
        Check(chat.Consultation.Answers.IsEmpty && chat.Consultation.NextQuestion?.Id == "V1",
            "ошибочный answer от модели не записывает ответ за оператора");

        StandChatSnapshot loadedOffline = StandChatSnapshot.Capture(disconnected, null, noChecks, TimeSpan.Zero, profile);
        string profileReply = chat.Reply(profileAction, loadedOffline, "профиль есть?");
        Check(profileReply.Contains(profile.Title, StringComparison.Ordinal)
            && profileReply.Contains(profile.Version, StringComparison.Ordinal)
            && profileReply.Contains("Стенд отключён", StringComparison.Ordinal)
            && chat.Consultation.Answers.IsEmpty, "загруженный профиль виден независимо от соединения и оценки");
        Check(chat.Reply(profileAction, loadedOffline, "Как называется профиль, который используется для диагностики?") == profileReply,
            "вопрос о названии профиля использует те же локальные сведения");
        ReceiverState mismatched = live with {
            Snapshot = new ReceivedSnapshot(healthy with { ConfigVersion = "synthetic-other" }, receivedAt, live.Origin)
        };
        Check(chat.Reply("""{"action":"stand_profile"}""", Capture(mismatched, age, noChecks), "какой у нас комплект правил?")
            .Contains("не соответствует данным подключённого стенда", StringComparison.Ordinal),
            "профиль загружен, но свежий пакет несовместим");
        Check(chat.Reply("""{"action":"stand_profile"}""", stale).Contains("нужна свежая телеметрия", StringComparison.Ordinal),
            "устаревший пакет не подтверждает совместимость профиля");
        DiagnosticChatSession manual = new DiagnosticChatSession(profile.StrategyKnowledge);
        const string yes = """{"action":"answer","fact_id":"V1","value":"true"}""";
        Check(manual.TryReplyLocally("Начнём ручную консультацию.")?.Contains("профиль определен?", StringComparison.Ordinal) == true,
            "только явный запуск переводит чат к первому ручному вопросу");
        Check(manual.TryReplyLocally("вроде да")?.Contains("Уточни", StringComparison.Ordinal) == true
            && manual.Reply(yes, online, "вроде да").Contains("Уточни", StringComparison.Ordinal)
            && manual.Consultation.Answers.IsEmpty, "неуверенный ответ не фиксирует V1");
        manual.Reply(yes, null, "профиль определён");
        manual.Reply(badAnswer, notLoaded, "профиль определён?");
        Check(manual.Consultation.Answers["V1"].Value?.Canonical == "true",
            "вопрос не заменяет ранее введённый факт");
        Check(manual.TryReplyLocally("профиль есть") is null,
            "явное утверждение в ручном диалоге остаётся доступно модели");
        Check(manual.Reply(dataAction, online, "тебе разве они не передаются?")
            .Contains("Ручная консультация", StringComparison.Ordinal) && manual.Consultation.Answers.Count == 1,
            "пояснение о телеметрии в ручном опросе сохраняет ответы");

        string status = chat.Reply("""{"action":"stand_status"}""", online);
        Check(status.Contains("A1", StringComparison.Ordinal) && status.Contains("DHT11", StringComparison.Ordinal),
            "вопрос об общем состоянии использует оценку стенда");
        string shortStatus = chat.Reply(summaryAction, online, "все ок то есть?");
        string visibility = chat.Reply(dataAction, online, "тебе разве они не передаются?");
        string testHelp = chat.Reply("""{"action":"stand_test_help"}""", online, "проведем тесты?");
        Check(shortStatus.Contains("активному профилю", StringComparison.Ordinal)
            && visibility.Contains("сводка свежей телеметрии", StringComparison.Ordinal)
            && testHelp.Contains("Начать проверку / окно", StringComparison.Ordinal),
            "вопросы со скриншотов получают ответы по состоянию, данным и запуску теста");
        Check(chat.Reply(summaryAction, degraded, "всё ок, то есть?").Contains("A2", StringComparison.Ordinal)
            && chat.Reply(dataAction, stopped, "тебе разве они не передаются?").Contains("Свежая сводка пока недоступна", StringComparison.Ordinal),
            "уточнения используют текущий снимок при ошибке и отключении");
        chat.Reply("""{"action":"stand_status"}""", online);
        string fallback = chat.Reply("""{"action":"clarify"}""", online, "и как это понять?");
        string mistakenNext = chat.Reply("""{"action":"next"}""", online, "проведём другие тесты?");
        chat.Reply(yes, online, "вроде да");
        Check(fallback.Contains("оценку стенда", StringComparison.Ordinal)
            && !mistakenNext.Contains("профиль определен?", StringComparison.Ordinal)
            && chat.Consultation.Answers.IsEmpty, "ошибка распознавания не переключает чат на ручной опрос");
        string changes = chat.Reply("""{"action":"stand_changes"}""", degraded);
        Check(changes.Contains("DHT11: данные получены → ошибка чтения", StringComparison.Ordinal)
            && changes.Contains("A1 → A2", StringComparison.Ordinal), "сравнение указывает изменение датчика и вывода");
        Check(chat.Reply("""{"action":"stand_changes"}""", degraded with { ContextId = degraded.ContextId + 1 })
            .Contains("нет более раннего состояния", StringComparison.Ordinal),
            "новое подключение начинает новое сравнение");
        StandChatSnapshot rebooted = Capture(failed with {
            Snapshot = new ReceivedSnapshot(withError with { BootId = "synthetic-reboot" }, receivedAt.AddSeconds(1), live.Origin)
        }, age, noChecks);
        chat.Reply("""{"action":"stand_status"}""", online);
        Check(rebooted.Outcome == "A2" && chat.Reply("""{"action":"stand_changes"}""", rebooted)
            .Contains("нет более раннего состояния", StringComparison.Ordinal),
            "перезапуск платы на том же порту начинает новое сравнение");
        Check(chat.Reply("""{"action":"stand_status"}""", replay).StartsWith("По записи:", StringComparison.Ordinal),
            "архивная оценка подписана в тексте чата");
        string check = chat.Reply("""{"action":"stand_check"}""", active, "Что сейчас проверяем?");
        string mistakenCheck = chat.Reply("""{"action":"off_topic"}""", active, "Что сейчас проверяем?");
        string mistakenAnswer = manual.Reply(yes, active, "Что сейчас проверяем?");
        string resume = chat.Reply("""{"action":"off_topic"}""", active);
        Check(check.Contains("OLED TEST", StringComparison.Ordinal)
            && mistakenCheck.Contains("OLED TEST", StringComparison.Ordinal)
            && mistakenAnswer.Contains("OLED TEST", StringComparison.Ordinal)
            && resume.Contains("Вернёмся", StringComparison.Ordinal) && resume.Contains("OLED TEST", StringComparison.Ordinal),
            "чат отвечает о текущей проверке и возвращается к её вопросу");
        string envelope = chat.MessageForModel("Что с датчиком?", active);
        Check(envelope.Contains("Что с датчиком?", StringComparison.Ordinal) && envelope.Contains("OLED", StringComparison.Ordinal)
            && !envelope.Contains(healthy.DeviceId, StringComparison.Ordinal) && !envelope.Contains(live.Origin, StringComparison.Ordinal)
            && !envelope.Contains("ContextId", StringComparison.OrdinalIgnoreCase),
            "в контекст идут реплика и статусы без ID устройства, подключения и пути источника");

        Console.WriteLine("ЛР6: снимок чата — ошибка DHT11, устаревание, Stop, replay, проверка и вопрос о профиле без записи V1");
    }

    private static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException("Контекст чата: " + message);
    }
}
