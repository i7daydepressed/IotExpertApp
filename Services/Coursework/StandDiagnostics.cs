using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using IotExpertApp.Models.Checks;
using IotExpertApp.Models.Live;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Checks;

namespace IotExpertApp.Services.Coursework;

internal enum StandFindingKind { Rule, Passed, Insufficient, Conflict, Unsupported }

internal sealed record StandFinding(string Title, string Message, StandFindingKind Kind, ImmutableArray<CourseworkAnswer> Answers);

internal sealed record StandDecision(string Key, string Source, StandFinding Finding, CourseworkRun Run) {
    internal string? ModuleId { get; init; }
    // У успешного теста microSD есть свой лист. Щелчок реле (CW-21) не доказывает состояние контактов.
    internal bool IsPassed => Finding.Kind == StandFindingKind.Passed || Run.RuleId == "CW-18";
    internal string Caption => Run.RuleId ?? (Finding.Kind == StandFindingKind.Passed ? "Успешно" : "Нет правила");

    private GuidedCheckResult? Input { get; init; }
    private CourseworkEngine? EvaluatedBy { get; init; }

    // Снимки приёмника неизменяемы. При очередном тике переиспользуем только
    // расчёт той же записи тем же движком, даже если ID и редакция совпадают.
    internal static StandDecision FromCheck(CourseworkEngine engine, GuidedCheckResult check, StandFeed? previous) {
        if (previous is not null) {
            foreach (var item in previous.History)
                if (ReferenceEquals(item.Input, check) && ReferenceEquals(item.EvaluatedBy, engine)) return item;
        }
        string key = $"check:{check.ContextId}:{check.Boot}:{check.RequestId}:{check.Revision}";
        string source = $"Проверка №{check.RequestId}";
        if (check.CompletedAt.HasValue) source += $" · {check.CompletedAt.Value.ToLocalTime():HH:mm:ss}";
        if (check.Revision > 0) source += $" · ред. {check.Revision + 1}";
        return Evaluate(engine, key, source, StandCheckMapping.Map(check)) with {
            ModuleId = check.Source, Input = check, EvaluatedBy = engine
        };
    }

    // Идентификатор листа определяет только общий механизм вывода.
    internal static StandDecision Evaluate(CourseworkEngine engine, string key, string source, StandFinding finding) {
        var run = engine.Run(finding.Answers);
        if (run.Status == CourseworkStatus.Invalid || run.Steps.Length != finding.Answers.Length
            || (finding.Kind == StandFindingKind.Rule && run.Outcome?.Kind != "recommendation")
            || (finding.Kind == StandFindingKind.Passed && (run.Steps.Length != 4 || run.Outcome is not null))
            || (finding.Kind == StandFindingKind.Insufficient && run.RuleId != "OUT-02")
            || (finding.Kind == StandFindingKind.Conflict && run.RuleId != "OUT-03"))
            throw new InvalidDataException("Факты проверки не соответствуют дереву решений.");
        return new StandDecision(key, source, finding, run);
    }
}

internal sealed record StandFeed(string Status, bool Connected, ImmutableArray<StandDecision> Decisions) {
    internal ImmutableArray<StandDecision> History { get; init; } = [];
    internal string? ActiveSource { get; init; }
    internal static readonly StandFeed Offline = new("Подключите ESP32 или разберите учебную проверку OLED.", false, []);
}

// Чтение уже принятого снимка. Ни переключение вкладок, ни открытие дерева не обращаются к UART.
internal static class StandDiagnostics {
    internal static StandFeed Read(CourseworkEngine engine, ReceiverState state, DeviceProfile? profile,
        ImmutableArray<GuidedCheckResult> results, TimeSpan age, StandFeed? previous = null) {
        if (!state.IsSerial && (state.Running || state.Completed))
            return new("Открыта запись. Для автоматической диагностики нужен живой поток ESP32.", false, []);
        if (!state.IsSerial || !state.Running) return StandFeed.Offline;
        if (state.Snapshot is not { Packet: var packet })
            return new("Ожидание первого пакета ESP32.", true, []);
        if (profile is null) return new("Ожидание профиля стенда.", true, []);
        if (profile.DeviceId != packet.DeviceId || profile.ConfigVersion != packet.ConfigVersion)
            return new("Устройство или конфигурация не совпадают с профилем ESP32.", true, []);

        bool fresh = !state.InvalidAfterLastPacket && age >= TimeSpan.Zero
            && age.TotalMilliseconds <= Math.Min(10_000, profile.PacketTimeoutMs);
        var observations = StandObservationMapping.Map(state, age).ToList();
        var items = ImmutableArray.CreateBuilder<StandDecision>();
        var history = ImmutableArray.CreateBuilder<StandDecision>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? active = null;

        // Приёмник добавляет проверки в порядке завершения, а активную — в конец.
        // В сводке учитывается последняя попытка каждого модуля, в истории — все редакции.
        for (int i = results.IsDefaultOrEmpty ? -1 : results.Length - 1; i >= 0; i--) {
            var check = results[i];
            if (state.ContextId <= 0 || check.ContextId != state.ContextId || check.Origin != state.Origin
                || check.Device != packet.DeviceId || check.Boot != packet.BootId
                || check.Firmware != packet.FirmwareVersion || check.Config != packet.ConfigVersion) continue;

            bool latest = seen.Add(check.Source);
            if (check.Active) {
                active = check.Source;
                var slot = StandCheckMapping.Module(check.Source).Slot;
                observations.RemoveAll(o => o.Answers[^1].Slot == slot);
                continue;
            }

            var decision = StandDecision.FromCheck(engine, check, previous);
            history.Add(decision);
            if (!fresh || !latest) continue;

            // Один PIR не должен давать две одинаковые строки. Для DHT11 сверяем
            // время попытки и завершения на той же плате в пределах одного запуска.
            if (check.Source is "pir" or "dht11") {
                var slot = StandCheckMapping.Module(check.Source).Slot;
                var observation = observations.FirstOrDefault(o => o.Answers[^1].Slot == slot);
                if (observation is not null) {
                    bool confirmedPir = decision.Run.RuleId == "CW-10";
                    bool laterRead = decision.IsPassed && packet.Observations
                        .FirstOrDefault(o => o.SourceId == "dht11")?.LastAttemptMs < check.Machine?.Finished;
                    if (!confirmedPir && !laterRead) continue;
                    observations.Remove(observation);
                }
            }
            items.Add(decision);
        }
        foreach (var observation in observations) {
            string target = observation.Answers[^1].Slot;
            items.Add(StandDecision.Evaluate(engine, "obs:" + target, "Телеметрия ESP32", observation));
        }

        string status = active is not null
            ? $"Идёт проверка модуля «{StandCheckMapping.Module(active).Title}». Дождитесь результата и ответьте на вопрос, если он появится."
            : items.Count == 0 ? "Для текущих показаний правил нет. Можно запустить проверку модуля."
            : $"Результатов диагностики — {items.Count}. Выберите строку, чтобы открыть путь в дереве.";
        return new(status, true, items.ToImmutable()) { History = history.ToImmutable(), ActiveSource = active };
    }

    // Встроенный учебный протокол из комплекта. Ответ на вопрос выбирает сам оператор.
    internal static StandDecision OledExample(CourseworkEngine engine, string answer) {
        if (answer is not ("Да" or "Нет" or "Неясно")) throw new ArgumentException("Выберите ответ об изображении.");
        string file = Path.Combine(AppContext.BaseDirectory, "CheckExamples", "interactive-oled-synthetic.jsonl");
        foreach (string line in File.ReadLines(file)) {
            if (!line.StartsWith("TEST_EVENT ", StringComparison.Ordinal)) continue;
            if (!CheckProtocol.TryParse(line, out var e, out var error)) throw new InvalidDataException(error);
            if (e is not { Source: "oled", Operation: "display_hold", Stage: "completed", Reason: "explicit_finish",
                    ProtocolVersion: 2, RequestId: ulong id } || e.Replayed) continue;
            var human = new HumanCheckAnswer(e.Device, e.Boot, id, e.Source, answer, DateTimeOffset.UtcNow, "Учебный ответ");
            var check = new GuidedCheckResult(e.Device, e.Boot, e.Firmware, e.Config, id, e.Source, e.Operation,
                "Учебная запись", 2, 30, null, null, "finished", "answered", TimeSpan.Zero, TimeSpan.Zero, null,
                e, human, true, null) { ResponseOutcome = "answered" };
            return StandDecision.Evaluate(engine, "demo:oled", "Учебная запись OLED · без платы", StandCheckMapping.Map(check));
        }
        throw new InvalidDataException("В учебной записи нет завершённой проверки OLED.");
    }
}
