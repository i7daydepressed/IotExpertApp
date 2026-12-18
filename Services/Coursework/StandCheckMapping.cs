using System.Collections.Immutable;
using System.Text.Json;
using IotExpertApp.Models.Checks;
using IotExpertApp.Services.Checks;

namespace IotExpertApp.Services.Coursework;

// Из одного снимка проверки извлекаем только входные факты. Правило и действие выбирает CourseworkEngine.
internal static class StandCheckMapping {
    internal static (string Title, string Slot) Module(string source) => source switch {
        "oled" => ("OLED", "display"),
        "microsd" => ("microSD", "card"),
        "relay_1" => ("Реле 1", "actuator"),
        "relay_2" => ("Реле 2", "actuator"),
        "light" => ("Свет", "light"),
        "ir" => ("ИК", "ir"),
        "pir" => ("PIR", "pir"),
        "dht11" => ("DHT11", "climate"),
        "esp32" => ("ESP32", ""),
        _ => ("Модуль", "")
    };

    internal static StandFinding Map(GuidedCheckResult result) {
        (string title, string slot) = Module(result.Source);
        if (slot.Length == 0)
            return new(title, result.Source == "esp32" ? "По измерению памяти нельзя установить смену запуска ESP32."
                : "Для этой операции в дереве нет ветви.", StandFindingKind.Unsupported, []);

        string origin = $"{result.Origin} · {title} №{result.RequestId}";
        CourseworkAnswer Fact(string id, string value) => new(id, value, origin);
        StandFinding Missing(string message) => new(title, message, StandFindingKind.Insufficient,
            [Fact("profile", "esp32"), Fact("quality", "insufficient")]);
        StandFinding Conflict(string message) => new(title, message, StandFindingKind.Conflict,
            [Fact("profile", "esp32"), Fact("quality", "conflicting")]);

        // Успешные проверки без собственного листа сохраняют путь только до объекта.
        StandFinding Finding(string? value, string message) {
            bool observation = slot is "pir" or "climate";
            ImmutableArray<CourseworkAnswer> path = [
                Fact("profile", "esp32"), Fact("quality", "verified"),
                Fact("domain", observation ? "observation" : "check"),
                Fact(observation ? "observation_target" : "check_target", slot)
            ];
            return value is null
                ? new(title, message, StandFindingKind.Passed, path)
                : new(title, message, StandFindingKind.Rule, path.Add(Fact(slot, value)));
        }

        if (result.Phase != "finished" || result.EndReason is "interrupted" or "uncertain"
            || result.Machine is not { Stage: "completed" or "failed" } machine)
            return Missing("Нет подтверждённого результата завершённой проверки.");
        if (result.ProtocolVersion is not (1 or 2) || result.ProtocolVersion != machine.ProtocolVersion
            || result.Operation != CheckProtocol.Operation(result.Source, result.ProtocolVersion)
            || (slot == "display" && result.ProtocolVersion != 2))
            return Missing("Версия протокола или операция не подходит для этой проверки.");
        if (machine.Device != result.Device || machine.Boot != result.Boot || machine.Firmware != result.Firmware
            || machine.Config != result.Config || machine.Source != result.Source || machine.Operation != result.Operation
            || result.RequestId == 0 || machine.RequestId != result.RequestId)
            return Conflict("Ответ платы относится к другой проверке или другому запуску.");
        HumanCheckAnswer? human = result.Human;
        if (human is not null && (human.Device != result.Device || human.Boot != result.Boot
            || human.RequestId != result.RequestId || human.Source != result.Source))
            return Conflict("Ответ оператора и данные платы относятся к разным проверкам.");

        // Время ожидания проверяет GuidedCheckCoordinator. Пропуск, тайм-аут и «Нет» имеют разный смысл.
        bool? answer = result.EndReason == "answered" && result.ResponseOutcome == "answered"
            ? human?.Answer switch { "Да" or "yes" or "Yes" => true, "Нет" or "no" or "No" => false, _ => null }
            : null;
        string noAnswer = result.EndReason == "timeout" ? "Время ответа истекло." : "Нет однозначного ответа оператора.";
        JsonElement data = machine.Data;
        if (data.ValueKind != JsonValueKind.Object) return Missing("Нет данных машинной проверки.");
        bool? Flag(string key) => data.TryGetProperty(key, out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean() : null;
        ulong? Number(string key) => data.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetUInt64(out ulong n) ? n : null;
        bool completed = machine.Stage == "completed" && machine.ErrorCode is null && (slot switch {
            "display" => machine.Reason is "explicit_finish" or "watchdog_expired" or "machine_check_complete",
            "pir" => machine.Reason == "raw_only_power_not_verified",
            _ => machine.Reason == "machine_check_complete"
        });

        switch (slot) {
            case "display":
                bool? sent = Flag("transfer_ok"), restored = Flag("dashboard_restored");
                if (sent == false) return Finding("transfer_error", "Плата сообщила об ошибке передачи тестового кадра.");
                if (sent == true && restored == false)
                    return Finding("restore_failed", "Кадр передан. Плата сообщила об ошибке возврата рабочего экрана.");
                if (!completed || sent != true || restored != true)
                    return Missing("Нужны итоговые данные о передаче кадра и возврате рабочего экрана.");
                const string confirmation = "Кадр передан, рабочий экран восстановлен. ";
                return answer switch {
                    false => Finding("invisible", confirmation + "Оператор не увидел тестовый рисунок."),
                    true => Finding(null, confirmation + "Оператор увидел тестовый рисунок."),
                    null => Missing(confirmation + noAnswer)
                };
            case "card":
                bool? clean = Flag("cleanup_ok"), retained = Flag("file_retained");
                if (clean == false || retained == true)
                    return Finding("cleanup_failed", retained == true ? "Тестовый файл остался на карте." : "Плата сообщила об ошибке очистки.");
                if (clean == true && retained == false) {
                    if (Flag("test_passed") == false) return Finding("io_failed", "Файловая операция не прошла. Очистка подтверждена.");
                    if (completed && Flag("test_passed") == true && Flag("file_created") == true)
                        return Finding("passed", "Файловый тест прошёл, тестовый файл удалён.");
                }
                return Missing("Для оценки microSD нужны результат файлового теста и сведения об очистке.");
            case "actuator":
                ulong? first = Number("in1_level"), second = Number("in2_level");
                if (!Number("pulse_started_ms").HasValue || data.TryGetProperty("off_command_ok", out _))
                    return Missing("Нет подтверждения штатного импульса реле.");
                if ((result.Source == "relay_1" ? first : second) == 0)
                    return Finding("restore_failed", "После импульса выход выбранного реле остался активным.");
                if (!completed || first != 1 || second != 1 || !Number("off_callback_ms").HasValue)
                    return Missing("Возврат выходов после импульса не подтверждён.");
                return answer switch {
                    true => Finding("click", "Возврат выходов подтверждён. Щелчок слышен, состояние контактов не измерялось."),
                    false => Finding("no_click", "Возврат выходов подтверждён. Оператор не услышал щелчок."),
                    null => Missing(noAnswer)
                };
            case "ir":
            case "light":
                if (!completed || Number("transition_count") is not ulong count)
                    return Missing("Нет числа переходов за завершённое окно наблюдения.");
                if (!answer.HasValue) return Missing(noAnswer);
                if (answer.Value != (count > 0))
                    return Conflict($"Переходов входа за время проверки — {count}. Ответ оператора расходится с измерением.");
                return count == 0
                    ? Finding("no_transition", "Плата не зафиксировала переходов, оператор не заметил реакции.")
                    : Finding(null, $"Переходов входа — {count}. Оператор подтвердил реакцию.");
            case "pir":
                return completed
                    ? Finding("power_unverified", "Плата передала уровень входа PIR без подтверждения питания.")
                    : Missing("Проверка входа не установила состояние питания PIR.");
            default:
                return completed && data.TryGetProperty("temperature_c", out JsonElement t) && t.ValueKind == JsonValueKind.Number
                    && data.TryGetProperty("humidity_pct", out JsonElement h) && h.ValueKind == JsonValueKind.Number
                    ? Finding(null, "Получены температура и влажность. Данных о сравнении с независимым прибором нет.")
                    : Missing("В ответе DHT11 нет счётчика ошибок подряд. Для выбора правила нужна история чтений из телеметрии.");
        }
    }
}
