using System;
using System.Collections.Generic;
using System.Linq;
using IotExpertApp.Models.Telemetry;

namespace IotExpertApp.Services.Coursework;

internal static class StandObservationMapping {
    private const ulong TimeoutMs = 10_000;

    // Профиль сверяется перед вызовом. Файл, остановленный поток и пустой порт
    // сами по себе не подтверждают ни поломку, ни занятость порта.
    internal static IEnumerable<StandFinding> Map(ReceiverState state, TimeSpan age) {
        if (!state.IsSerial || !state.Running || state.Snapshot is null || age < TimeSpan.Zero) yield break;
        TelemetryPacket packet = state.Snapshot.Packet;

        // По условиям дерева ошибка формата приоритетнее тайм-аута.
        // Общие счетчики Invalid и Missing могут относиться к прошлому запуску.
        if (state.InvalidAfterLastPacket) {
            yield return Finding("Формат кадра", "После ошибки разбора телеметрии корректных кадров пока нет.",
                "stream", "schema");
            yield break;
        }
        if (age.TotalMilliseconds > TimeoutMs) {
            yield return Finding("Поток данных", "Более 10 с нет нового кадра. Ошибок разбора после последнего кадра нет.",
                "stream", "stale");
            yield break;
        }

        if (state.PreviousPacket is { } previous && previous.DeviceId == packet.DeviceId) {
            if (previous.BootId != packet.BootId) {
                yield return Finding("Перезапуск ESP32", "Между двумя кадрами того же устройства изменился boot_id.",
                    "runtime", "reboot");
            } else if (packet.Sequence > previous.Sequence && packet.Sequence - previous.Sequence > 1) {
                yield return Finding("Пропуск кадров",
                    $"Номера соседних кадров одного запуска — {previous.Sequence} и {packet.Sequence}.",
                    "stream", "gap");
            }
        }

        var dht = packet.Observations.FirstOrDefault(o => o.SourceId == "dht11");
        if (dht is { Enabled: true, Status: "error", LastAttemptMs: ulong attempt }
            && attempt <= packet.UptimeMs && packet.UptimeMs - attempt <= TimeoutMs
            && age.TotalMilliseconds <= TimeoutMs - (packet.UptimeMs - attempt)) {
            // Одна ошибка означает «после успеха» только при наличии самого успеха.
            if (dht.ConsecutiveErrors >= 2) {
                yield return Finding("DHT11", $"Неудачных чтений подряд — {dht.ConsecutiveErrors}.",
                    "climate", "repeated");
            } else if (dht.ConsecutiveErrors == 1 && dht.AttemptCount == 1 && dht.LastSuccessMs is null) {
                yield return Finding("DHT11", "Первая попытка чтения завершилась ошибкой.",
                    "climate", "first");
            } else if (dht.ConsecutiveErrors == 1 && dht.AttemptCount > 1 && dht.LastSuccessMs < attempt) {
                yield return Finding("DHT11", "После успешного чтения последняя попытка завершилась ошибкой.",
                    "climate", "isolated");
            }
        }

        if (packet.Observations.Any(o => o is { SourceId: "pir", Status: "unavailable", ErrorDetail: "power_not_verified" }))
            yield return Finding("Питание PIR", "Прошивка сообщает, что питание PIR не подтверждено.",
                "pir", "power_unverified");
    }

    private static StandFinding Finding(string title, string message, string target, string value) {
        const string origin = "Телеметрия стенда";
        string domain = target == "stream" ? "transport" : "observation";
        return new StandFinding(title, message, StandFindingKind.Rule, [
            new("profile", "esp32", origin), new("quality", "verified", origin),
            new("domain", domain, origin), new(domain + "_target", target, origin), new(target, value, origin)
        ]);
    }
}
