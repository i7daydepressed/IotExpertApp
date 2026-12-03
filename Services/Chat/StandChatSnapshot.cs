using System;
using System.Collections.Immutable;
using System.Linq;
using IotExpertApp.Models.Checks;
using IotExpertApp.Models.Knowledge;
using IotExpertApp.Models.Live;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Checks;
using IotExpertApp.Services.Live;

namespace IotExpertApp.Services.Chat;

public sealed record StandChatReading(string Source, string Name, string Status) {
    public string? Detail { get; init; }
}
public sealed record StandChatCheck(string Name, string Phase, string Summary, string? Question);
public sealed record StandChatProfile(string Title, string Version, bool? MatchesSource);

// ContextId и подписи из базы знаний предназначены для интерфейса приложения.
public sealed record StandChatSnapshot(long ContextId, string Mode, long? AgeMs, string Title,
    string? Recommendation, string? Outcome, ImmutableArray<StandChatReading> Readings, StandChatCheck? Check) {
    private static readonly ImmutableArray<StandChatReading> ModuleInventory = CheckProtocol.Sources
        .Select(source => new StandChatReading(source, ModuleName(source), "unknown"))
        .ToImmutableArray();

    private (string Device, string Boot, string Firmware, string Config, string Profile)? Identity { get; init; }
    public StandChatProfile? Profile { get; init; }
    public bool ProfileLoading { get; init; }
    public ulong? UptimeMs { get; init; }
    public bool IncludesCheckAnswers { get; init; }
    public ImmutableArray<StandChatReading> Modules { get; init; } = ModuleInventory;
    public bool IsComparable => !Readings.IsDefaultOrEmpty;

    public bool CanCompareWith(StandChatSnapshot? other) => other is { IsComparable: true } && IsComparable
        && ContextId == other.ContextId && Mode == other.Mode && Identity == other.Identity;

    public static StandChatSnapshot Capture(ReceiverState state, LiveAssessment? assessment,
        ImmutableArray<GuidedCheckResult> checks, TimeSpan packetAge, DeviceProfile? loadedProfile, bool profileLoading = false) {
        ReceivedSnapshot? snapshot = state.Snapshot;
        string mode = state.IsSerial && state.Running ? "live"
            : !state.IsSerial && (state.Running || state.Completed) ? "replay" : "offline";
        long? ageMs = mode == "live" && snapshot is not null ? Math.Max(0, (long)packetAge.TotalMilliseconds) : null;
        StandChatProfile? profileInfo = null;
        if (loadedProfile is not null) {
            bool? matchesSource = snapshot is not null && (mode == "replay"
                || mode == "live" && packetAge.TotalMilliseconds <= loadedProfile.PacketTimeoutMs)
                ? MatchesProfile(snapshot.Packet, loadedProfile) : null;
            profileInfo = new StandChatProfile(loadedProfile.Title, loadedProfile.Version, matchesSource);
        }
        StandChatSnapshot Empty(string title, StandChatCheck? check = null) =>
            new StandChatSnapshot(state.ContextId, mode, ageMs, title, null, null, ImmutableArray<StandChatReading>.Empty, check) {
                Profile = profileInfo,
                ProfileLoading = profileLoading
            };

        if (mode == "offline") return Empty("Стенд отключён");
        if (snapshot is null) return Empty(mode == "live" ? "Ожидание телеметрии" : "В записи пока нет телеметрии");
        if (assessment is null || !ReferenceEquals(assessment.Snapshot, snapshot))
            return Empty("Для этого снимка пока нет оценки по профилю");

        TelemetryPacket packet = snapshot.Packet;
        DeviceProfile profile = assessment.Profile;
        if (!MatchesProfile(packet, profile))
            return Empty("Профиль не соответствует подключённому устройству");
        StandChatCheck? check = mode == "live" ? CaptureCheck(state.ContextId, packet, checks) : null;
        if (mode == "live" && packetAge.TotalMilliseconds > profile.PacketTimeoutMs)
            return Empty("Нет свежей телеметрии", check);
        ImmutableArray<StandChatReading> readings = profile.Sources
            .Select(source => new StandChatReading(source.SourceId, ModuleName(source.SourceId),
                LiveAssessmentService.Normalize(source, state, packetAge)))
            .ToImmutableArray();
        ImmutableArray<StandChatReading> modules = CaptureModules(packet, readings);
        if (assessment.Diagnostic is null)
            return Empty("Оценка по профилю ещё не рассчитана", check) with { UptimeMs = packet.UptimeMs, Modules = modules };

        string? goal = assessment.Diagnostic.Status == InferenceStatus.Success
            && assessment.Strategy is { Status: InferenceStatus.Success } strategy
            ? LiveAssessmentService.Goal(strategy) : null;
        ConsultationOutcome? outcome = null;
        if (goal is "A1" or "A2" or "A3" or "A4" or "NEED_DATA" or "CHECK_DATA" or "NO_PROFILE"
            or "NEED_INTERVENTION" or "NEED_PRIORITY" or "NO_STRATEGY")
            profile.StrategyKnowledge.Outcomes.TryGetValue(goal, out outcome);

        return new StandChatSnapshot(state.ContextId, mode, ageMs, outcome?.Title ?? "Стратегия пока не подтверждена",
            outcome?.Description, outcome is null ? null : goal, readings, check) {
            Profile = profileInfo,
            ProfileLoading = profileLoading,
            UptimeMs = packet.UptimeMs,
            IncludesCheckAnswers = assessment.Evaluation?.IncludeChecks == true,
            Modules = modules,
            Identity = (packet.DeviceId, packet.BootId, packet.FirmwareVersion, packet.ConfigVersion, profile.Sha256)
        };
    }

    private static ImmutableArray<StandChatReading> CaptureModules(TelemetryPacket packet, ImmutableArray<StandChatReading> readings) =>
        ModuleInventory.Select(module => {
            StandChatReading? reading = readings.FirstOrDefault(item => item.Source == module.Source);
            Observation? observation = packet.Observations.FirstOrDefault(item => item.SourceId == module.Source);
            string? observedStatus = observation?.Status;
            string status = reading?.Status ?? (observedStatus is "disabled" or "not_polled" or "unavailable" or "error" or "ok"
                ? observedStatus : "unknown");
            string? detail = (module.Source, status, observation?.ErrorDetail) switch {
                ("pir", "unavailable", "power_not_verified") => "питание PIR не подтверждено",
                ("microsd", "error", "sd_mount") => "ошибка монтирования microSD",
                _ => null
            };
            return module with { Status = status, Detail = detail };
        }).ToImmutableArray();

    private static bool MatchesProfile(TelemetryPacket packet, DeviceProfile profile) =>
        packet.DeviceId == profile.DeviceId && packet.ConfigVersion == profile.ConfigVersion;

    private static StandChatCheck? CaptureCheck(long contextId, TelemetryPacket packet, ImmutableArray<GuidedCheckResult> checks) {
        if (checks.IsDefaultOrEmpty) return null;
        bool Matches(GuidedCheckResult check) => check.ContextId == contextId && check.Device == packet.DeviceId
            && check.Boot == packet.BootId && check.Config == packet.ConfigVersion && check.Firmware == packet.FirmwareVersion;
        GuidedCheckResult? result = checks.LastOrDefault(check => check.Active && Matches(check)) ?? checks.LastOrDefault(Matches);
        if (result is null) return null;

        string? question = result.Phase == "answer" ? result.Source switch {
            "oled" => "Видны рамка, диагонали и OLED TEST?",
            "relay_1" or "relay_2" => "Был слышен щелчок выбранного реле?",
            "light" or "ir" or "pir" => "Вы заметили реакцию во время измерительного окна?",
            _ => null
        } : null;
        string summary = result.Phase switch {
            "starting" => "Проверка запускается.",
            "machine" => "Проверка выполняется.",
            "answer" => "Проверка ждёт наблюдения оператора.",
            "finishing" => "Ожидается подтверждение завершения проверки.",
            _ => CompletedCheckSummary(result)
        };
        string phase = result.Phase switch {
            "starting" or "machine" or "answer" or "finishing" or "finished" or "interrupted" or "uncertain" => result.Phase,
            _ => "unknown"
        };
        return new StandChatCheck(ModuleName(result.Source), phase, summary, question);
    }

    private static string CompletedCheckSummary(GuidedCheckResult result) {
        if (result.Inference is not null) return ModuleCheckAssessment.Summary(result);

        ModuleEvidence evidence = EvidenceAssessmentService.Normalize(result);
        string machine = result.Phase is "interrupted" or "uncertain" ? "Итог машинной проверки не подтверждён." : evidence.Machine switch {
            "ok" => "Машинная часть проверки завершилась штатно.",
            "error" => "Машинная часть сообщила об ошибке.",
            "rejected" => "Проверка отклонена или отменена.",
            _ => "Нет подтверждённого результата машинной части."
        };
        string? human = evidence.Human switch {
            "yes" => "Оператор ответил «Да».",
            "no" => "Оператор ответил «Нет».",
            "unknown" or "unclear" => "Оператор не уверен в наблюдении.",
            "skipped" => "Оператор пропустил вопрос.",
            "timeout" => "Время ответа оператора истекло.",
            "absent" => "Ответ оператора отсутствует.",
            _ => null
        };
        return human is null ? machine : machine + " " + human;
    }

    private static string ModuleName(string source) => source switch {
        "esp32" => "ESP32",
        "oled" => "OLED",
        "dht11" => "DHT11",
        "light" => "Датчик света",
        "ir" => "ИК-датчик",
        "pir" => "PIR",
        "microsd" => "microSD",
        "relay_1" => "Реле 1",
        "relay_2" => "Реле 2",
        _ => "Модуль стенда"
    };
}
