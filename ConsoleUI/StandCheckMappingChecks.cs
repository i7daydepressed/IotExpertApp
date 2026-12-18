using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using IotExpertApp.Models.Checks;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Checks;
using IotExpertApp.Services.Coursework;
using IotExpertApp.ViewModels;
using IotExpertApp.Services.Live;
using IotExpertApp.Services.Telemetry;

namespace IotExpertApp.ConsoleUI;

internal static class StandCheckMappingChecks {
    internal static void Run(CourseworkEngine engine) {
        int count = 0;
        void Expect(GuidedCheckResult result, string expected) {
            StandFinding finding = StandCheckMapping.Map(result);
            var run = StandDecision.Evaluate(engine, "test", "Проверка преобразования", finding).Run;
            bool valid = expected switch {
                "passed" => finding.Kind == StandFindingKind.Passed && run.Status == CourseworkStatus.Waiting
                    && run.Steps.Length == 4 && run.RuleId is null,
                "unsupported" => finding.Kind == StandFindingKind.Unsupported && finding.Answers.IsEmpty,
                "OUT-02" => finding.Kind == StandFindingKind.Insufficient && run.RuleId == expected,
                "OUT-03" => finding.Kind == StandFindingKind.Conflict && run.RuleId == expected,
                _ => finding.Kind == StandFindingKind.Rule && run.RuleId == expected && run.Steps.Length == 5
            };
            count++;
            if (!valid || finding.Answers.Any(a => a.Origin == "ручной ввод"))
                throw new InvalidOperationException($"Проверка {count} ({result.Source}): ожидалось {expected}, получено {finding.Kind} {run.RuleId}. {finding.Message}");
        }

        // Машинные события берём из комплекта. Операторские ответы и изменения полей задаются только для теста.
        var events = Events("interactive-oled-synthetic.jsonl").ToArray();
        var oled = events.First(e => e.Kind == "lifecycle" && e.Reason == "explicit_finish");
        var negative = Row(oled, "Нет");
        Expect(negative, "CW-13");
        Expect(Row(oled, "Да"), "passed");
        Expect(Row(oled, "No"), "CW-13");
        Expect(Row(oled, "Yes"), "passed");
        Expect(Row(events.First(e => e.Reason == "oled_draw_failed")), "CW-12");
        Expect(Row(events.First(e => e.Reason == "oled_restore_failed"), "Да"), "CW-14");
        Expect(Row(events.First(e => e.Reason == "watchdog_expired"), end: "early_end"), "OUT-02");
        Expect(Row(events.First(e => e.Kind == "ready")), "OUT-02");
        Expect(Row(oled, "Неясно"), "OUT-02");
        Expect(Row(oled, "Не проверял"), "OUT-02");
        Expect(Row(oled, end: "timeout"), "OUT-02");
        Expect(negative with { Phase = "finishing" }, "OUT-02");
        Expect(negative with { EndReason = "interrupted" }, "OUT-02");
        Expect(negative with { ResponseOutcome = "timeout" }, "OUT-02");
        Expect(negative with { Boot = "другая загрузка" }, "OUT-03");
        Expect(negative with { Human = negative.Human! with { RequestId = oled.RequestId!.Value + 1 } }, "OUT-03");
        Expect(Row(oled with { Reason = "unknown" }, "Нет"), "OUT-02");
        Expect(Row(oled with { Data = JsonSerializer.SerializeToElement(new { transfer_ok = true }) }, "Нет"), "OUT-02");

        var sample = Events("real-selective.jsonl").Where(e => e.Stage == "completed" && e.Kind == "lifecycle").ToArray();
        CheckEvent Example(string source) => sample.First(e => e.Source == source);
        Expect(Row(Example("oled"), "Нет"), "OUT-02"); // протокол v1 без удержания рисунка
        Expect(Row(Example("esp32")), "unsupported");
        Expect(Row(Example("pir")), "CW-10");
        Expect(Row(Example("dht11")), "passed");
        Expect(Row(Example("dht11") with { Stage = "failed" }), "OUT-02");
        var sd = Example("microsd");
        CheckEvent FileTest(bool? cleanup, bool retained) => sd with {
            Stage = "failed", Data = JsonSerializer.SerializeToElement(new { test_passed = false, cleanup_ok = cleanup, file_retained = retained })
        };
        Expect(Row(sd), "CW-18");
        Expect(Row(FileTest(true, false)), "CW-16");
        Expect(Row(FileTest(true, true)), "CW-17");
        Expect(Row(FileTest(false, false)), "CW-17");
        Expect(Row(FileTest(null, false)), "OUT-02");

        var pulses = new List<CheckEvent>();
        foreach (string channel in new[] { "relay_1", "relay_2" }) {
            pulses.Add(Pulse(1));
            CheckEvent Pulse(int level) => sd with {
                Source = channel, Operation = "pulse", HumanConfirmation = "relay_click",
                Data = JsonSerializer.SerializeToElement(new {
                    pulse_started_ms = 10, off_callback_ms = 910,
                    in1_level = channel == "relay_1" ? level : 1, in2_level = channel == "relay_2" ? level : 1
                })
            };
            Expect(Row(Pulse(1), "Нет"), "CW-19");
            Expect(Row(Pulse(0) with { Stage = "failed" }), "CW-20");
            Expect(Row(Pulse(1), "Да"), "CW-21");
            Expect(Row(Pulse(1), end: "timeout"), "OUT-02");
            Expect(Row(Pulse(0) with { Stage = "cancelled" }), "OUT-02");
        }
        foreach (string source in new[] { "light", "ir" }) {
            var input = Example(source);
            var changed = input with { Data = JsonSerializer.SerializeToElement(new { transition_count = 2 }) };
            Expect(Row(input, "Нет"), source == "light" ? "CW-22" : "CW-23");
            Expect(Row(input, "Да"), "OUT-03");
            Expect(Row(changed, "Нет"), "OUT-03");
            Expect(Row(changed, "Да"), "passed");
            Expect(Row(input, "Не проверял"), "OUT-02");
        }
        Console.WriteLine($"Стенд → дерево: {count} проверок на записях и синтетических данных. Команды не отправлялись.");
        VerifyFeed(engine, oled, FileTest(true, false), sd, pulses, Example("pir"), Example("dht11"));
    }

    // Смешиваем записи разных операций только после привязки к одной синтетической сессии.
    private static void VerifyFeed(CourseworkEngine engine, CheckEvent oled, CheckEvent faultySd,
        CheckEvent goodSd, List<CheckEvent> pulses, CheckEvent pir, CheckEvent dht) {
        if (!new TelemetryParser().TryParse(ReceiverChecks.CreateSyntheticPacket(), out var packet, out string error)
            || packet is null) throw new InvalidDataException(error);
        var profile = new DeviceProfileService().Load(Path.Combine(AppContext.BaseDirectory, "DeviceProfiles",
            "esp32-observability.json")) with { DeviceId = packet.DeviceId, ConfigVersion = packet.ConfigVersion };
        const string origin = "synthetic: coursework";
        var snapshot = new ReceivedSnapshot(packet, DateTimeOffset.UtcNow, origin);
        var state = new ReceiverState("приём", origin, 1, 0, 0, 0, 0, 0, 0, "", snapshot, 0, true, false, false, "", "")
            { IsSerial = true, ContextId = 1 };
        GuidedCheckResult Test(CheckEvent e, ulong id, string? answer = null) => Row(e with {
            Device = packet.DeviceId, Boot = packet.BootId, Firmware = packet.FirmwareVersion,
            Config = packet.ConfigVersion, RequestId = id
        }, answer) with { ContextId = state.ContextId, CompletedAt = snapshot.ReceivedAt };
        StandFeed Read(ImmutableArray<GuidedCheckResult> results, ReceiverState? current = null, int age = 0) =>
            StandDiagnostics.Read(engine, current ?? state, profile, results, TimeSpan.FromSeconds(age));
        int count = 0;
        void Check(bool valid, string name) {
            if (!valid) throw new InvalidOperationException("Сводка стенда: " + name);
            count++;
        }

        var display = Test(oled, 1, "Нет");
        var card = Test(faultySd, 2);
        var first = Read([display, card]);
        Check(first.Decisions.Select(d => d.Run.RuleId).SequenceEqual(["CW-16", "CW-13", "CW-10"])
            && first.History.Length == 2 && first.Decisions[^1].ModuleId is null, "microSD, OLED и наблюдение PIR");
        var tick = StandDiagnostics.Read(engine, state, profile, [display, card], TimeSpan.Zero, first);
        Check(ReferenceEquals(tick.History[0], first.History[0]) && ReferenceEquals(tick.History[1], first.History[1]),
            "тик с теми же снимками повторно использует расчёт");
        var replaced = StandDiagnostics.Read(engine, state, profile, [display with { }, Test(goodSd, 2)], TimeSpan.Zero, tick);
        Check(!ReferenceEquals(replaced.History[1], tick.History[1]) && replaced.History[0].Run.RuleId == "CW-18",
            "совпадения ID недостаточно для повторного использования расчёта");
        var reloaded = StandDiagnostics.Read(CourseworkEngine.LoadDefault(), state, profile, [display, card], TimeSpan.Zero, first);
        Check(!ReferenceEquals(reloaded.History[0], first.History[0]), "новый движок пересчитывает историю");
        var retry = Test(oled, 3, "Да");
        var busy = Read([display, card, retry with { Phase = "finishing" }]);
        Check(busy.ActiveSource == "oled" && busy.History.Length == 2 &&
            busy.Decisions.Select(d => d.Run.RuleId).SequenceEqual(["CW-16", "CW-10"]), "проверяется только OLED");
        var second = Read([display, card, retry]);
        Check(second.Decisions.Length == 3 && second.Decisions[0].IsPassed && second.Decisions[0].Run.RuleId is null
            && second.Decisions[1].Key == first.Decisions[0].Key, "успех OLED заменяет только прошлый результат OLED");
        Check(second.History.Length == 3 && second.History[2].Key == first.Decisions[1].Key
            && second.History[2].Run.RuleId == "CW-13", "предыдущий маршрут не изменился");
        var revised = Read([display with { EndReason = "uncertain" }, display with { Revision = 1 }]);
        Check(revised.History.Length == 2 && revised.History[0].Key != revised.History[1].Key
            && revised.History[0].Source != revised.History[1].Source && revised.Decisions[0].Run.RuleId == "CW-13",
            "редакции одного запроса различимы");
        var modules = Read([card, Test(goodSd, 3), Test(pulses[0], 4, "Да"), Test(pulses[1], 5, "Нет"), Test(pir, 6)]);
        Check(modules.Decisions.Select(d => d.ModuleId).SequenceEqual(["pir", "relay_2", "relay_1", "microsd"])
            && modules.Decisions.Select(d => d.Run.RuleId).SequenceEqual(["CW-10", "CW-19", "CW-21", "CW-18"])
            && modules.Decisions.Single(d => d.IsPassed).ModuleId == "microsd", "PIR без дублей, разные реле и успешная microSD");
        var stale = Read([display, card], age: 11);
        Check(stale.Decisions.Single().Run.RuleId == "CW-03" && stale.History.Length == 2, "тайм-аут не стирает историю");
        var broken = Read([display, card], state with { InvalidAfterLastPacket = true });
        Check(broken.Decisions.Single().Run.RuleId == "CW-04" && broken.History.Length == 2, "ошибка формата");
        foreach (var other in new[] { state with { Running = false }, state with { IsSerial = false },
            state with { ContextId = 2 }, state with { Origin = "другой порт" } })
            Check(Read([display, card], other).History.IsEmpty, "история ограничена подключением");
        Check(Read([display with { Boot = "old" }, display with { Firmware = "other" },
            display with { Config = "old" }, display with { Device = "other" }, card]).History.Single().Run.RuleId == "CW-16",
            "чужие проверки не попадают в историю");

        var errors = packet.Observations.Select(o => o.SourceId == "dht11" ? o with {
            Status = "error", ConsecutiveErrors = 2, AttemptCount = 3, LastSuccessMs = 10, LastAttemptMs = 75
        } : o).ToArray();
        var failed = state with { Snapshot = snapshot with { Packet = packet with { Observations = errors } } };
        var recentError = Read([Test(dht with { Finished = 50 }, 1)], failed);
        Check(recentError.Decisions.Select(d => d.Run.RuleId).SequenceEqual(["CW-08", "CW-10"])
            && recentError.History.Single().IsPassed, "свежая ошибка DHT11 после успешного теста");
        var recovered = Read([Test(dht with { Finished = 90 }, 1)], failed);
        Check(recovered.Decisions.Length == 2 && recovered.Decisions[0].IsPassed, "новый успешный тест DHT11");
        // Проверяем переходы из списка и истории через ту же модель, что и кнопки интерфейса.
        var vm = new CourseworkViewModel();
        vm.Answer("profile", "esp32");
        vm.UpdateStand(state, profile, [display, card], TimeSpan.Zero);
        Check(!vm.IsStand && vm.LatestCheck?.Run.RuleId == "CW-16", "последняя проверка и ручной опрос");
        vm.OpenStand(first.Decisions[1].Key);
        Check(vm.Session?.RuleId == "CW-13" && !vm.IsHistory, "переход к выбранной строке");
        vm.HideCheckShortcut();
        Check(vm.LatestCheck is null, "при выборе другой карточки прежняя ссылка скрыта");
        var chosen = vm.Session;
        vm.UpdateStand(state, profile, [display, card, Test(goodSd, 3)], TimeSpan.Zero);
        Check(ReferenceEquals(chosen, vm.Session) && vm.LatestCheck?.Run.RuleId == "CW-18",
            "повторная проверка microSD сохраняет выбранный OLED");
        vm.UpdateStand(state, profile, [display, card, retry], TimeSpan.Zero);
        Check(vm.Selection?.IsPassed == true && !vm.HasOutcome, "тот же модуль показывает новый результат");
        vm.OpenHistory(first.Decisions[1].Key);
        vm.UpdateStand(state, profile, [display, card, retry], TimeSpan.FromSeconds(11));
        Check(vm.IsHistory && vm.Session?.RuleId == "CW-13" && vm.Feed.Decisions.Single().Run.RuleId == "CW-03",
            "исторический выбор отделён от текущих показаний");
        vm.UpdateStand(state with { Running = false }, profile, [display, card, retry], TimeSpan.Zero);
        Check(!vm.IsHistory && vm.Selection is null && vm.Feed.History.IsEmpty, "сброс истории при остановке");
        vm.OpenManual();
        Check(vm.HasQuestion && vm.Route.Length == 1, "сохранение ручного ответа после просмотра истории");
        Console.WriteLine($"Сводка стенда: {count} проверок состава, истории и границ сеанса на искусственных данных.");
    }

    private static IEnumerable<CheckEvent> Events(string file) {
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "CheckExamples", file))) {
            if (!line.StartsWith("TEST_EVENT ", StringComparison.Ordinal)) continue;
            if (!CheckProtocol.TryParse(line, out CheckEvent? e, out string error)) throw new InvalidDataException(error);
            yield return e!;
        }
    }

    private static GuidedCheckResult Row(CheckEvent e, string? answer = null, string? end = null) {
        end ??= answer is null ? "machine" : "answered";
        var human = answer is null ? null : new HumanCheckAnswer(e.Device, e.Boot, e.RequestId!.Value, e.Source!,
            answer, DateTimeOffset.UtcNow, "Учебный ответ");
        return new GuidedCheckResult(e.Device, e.Boot, e.Firmware, e.Config, e.RequestId!.Value, e.Source!, e.Operation!,
            "synthetic: coursework", e.ProtocolVersion, 30, null, null, "finished", end, TimeSpan.Zero, TimeSpan.Zero,
            null, e, human, false, null) { ResponseOutcome = end };
    }
}
