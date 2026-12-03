using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Unicode;

namespace IotExpertApp.Services.Chat;

internal sealed class StandChatConversation {
    private static readonly JsonSerializerOptions MessageOptions = new JsonSerializerOptions {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Cyrillic, UnicodeRanges.GeneralPunctuation)
    };
    private static readonly Regex OutcomeCodes = new Regex(
        @"\b(?:A[1-4]|NEED_DATA|CHECK_DATA|NO_PROFILE|NEED_INTERVENTION|NEED_PRIORITY|NO_STRATEGY)\b",
        RegexOptions.CultureInvariant);
    private StandChatSnapshot? previousReport;
    private string? lastAction;

    public string MessageWithSnapshot(string message, StandChatSnapshot? snapshot, string computerTime) {
        StandChatSnapshot? previous = ComparablePrevious(snapshot);
        return JsonSerializer.Serialize(new {
            message,
            topic = lastAction,
            computer_time = computerTime,
            stand = snapshot is null ? null : new {
                source = snapshot.Mode,
                age_ms = snapshot.AgeMs,
                uptime_ms = snapshot.UptimeMs,
                uptime_display = snapshot.UptimeMs is ulong uptime ? FormatUptime(uptime) : null,
                outcome = snapshot.Outcome,
                title = snapshot.Title,
                recommendation = snapshot.Recommendation,
                assessment_basis = snapshot.IncludesCheckAnswers
                    ? "Оценка учитывает обязательные источники и принятые ответы выборочных проверок. Статус дополнительного модуля сам по себе не меняет оценку."
                    : "Оценка учитывает обязательные источники из readings. Статусы остальных модулей из modules показываются отдельно.",
                readings = snapshot.Readings.Select(item => new { id = item.Source, name = item.Name, status = StatusText(item) }),
                modules = snapshot.Modules.Select(item => new { id = item.Source, name = item.Name, status = StatusText(item), detail = item.Detail }),
                profile = snapshot.Profile is StandChatProfile profile
                    ? new { title = profile.Title, version = profile.Version, matches_source = profile.MatchesSource } : null,
                profile_loading = snapshot.ProfileLoading,
                test_help = DescribeTestHelp(snapshot),
                check = snapshot.Check is StandChatCheck check
                    ? new { name = check.Name, phase = check.Phase, summary = check.Summary, question = check.Question }
                    : null,
                comparison = previous is null ? null : new {
                    previous_outcome = previous.Outcome,
                    changed_readings = ChangedReadings(snapshot, previous)
                        .Select(pair => new { name = pair.Now.Name, before = StatusText(pair.Before), now = StatusText(pair.Now) })
                }
            }
        }, MessageOptions);
    }

    public string Reply(string action, StandChatSnapshot? snapshot, string? source, string? text = null) {
        lastAction = action;
        StandChatSnapshot? previous = ComparablePrevious(snapshot);
        bool showText = CanShowText(action, snapshot, text);
        if (action is "stand_status" or "stand_summary" or "stand_changes" or "stand_diagnosis") previousReport = snapshot;

        if (showText && text is not null && snapshot is not null) {
            if (action == "stand_check" && snapshot.Check?.Question is string question
                && !text.Contains(question, StringComparison.OrdinalIgnoreCase)) return text + "\n" + question;
            if (action is "stand_status" or "stand_summary" or "stand_changes" or "stand_diagnosis" && snapshot.Outcome is string outcome)
                return text + "\nОценка приложения — " + outcome + ".";
            return text;
        }

        return action switch {
            "stand_changes" => DescribeChanges(snapshot, previous),
            "stand_check" => DescribeCheck(snapshot),
            "stand_profile" => DescribeProfile(snapshot),
            "stand_summary" => DescribeSummary(snapshot),
            "stand_data" => DescribeData(snapshot),
            "stand_test_help" => DescribeTestHelp(snapshot),
            "stand_modules" => DescribeModules(snapshot),
            "stand_uptime" => DescribeUptime(snapshot),
            "stand_diagnosis" => DescribeDiagnosis(snapshot),
            "stand_reply" => DescribeData(snapshot),
            "stand_suggestion" => SuggestModule(snapshot),
            _ => DescribeStand(snapshot, source)
        };
    }

    public bool CanUseModelText(string action, StandChatSnapshot? snapshot) => snapshot is not null
        && action != "stand_test_help" && (action != "stand_check" || snapshot.Check is not null)
        && (action != "stand_changes" || ComparablePrevious(snapshot) is not null)
        && (action != "stand_uptime" || snapshot.UptimeMs is not null);

    public bool CanShowText(string action, StandChatSnapshot? snapshot, string? text) =>
        text is { Length: > 0 and <= 1200 } && CanUseModelText(action, snapshot)
        && (action != "stand_uptime" || snapshot?.UptimeMs is ulong uptime
            && text.Contains(FormatUptime(uptime), StringComparison.Ordinal)
            && (snapshot.Mode != "replay" || text.Contains("запис", StringComparison.OrdinalIgnoreCase)))
        && (action != "stand_suggestion" || IsModuleSuggestion(snapshot, text))
        && OutcomeCodes.Matches(text).All(match => match.Value == snapshot?.Outcome
            || action == "stand_changes" && match.Value == ComparablePrevious(snapshot)?.Outcome);

    public static bool IsModuleSuggestion(StandChatSnapshot? snapshot, string? text) =>
        text is not null && snapshot is not null
        && snapshot.Modules.Count(module => text.Contains(module.Name, StringComparison.OrdinalIgnoreCase)) is 1 or 2;

    public string? Resume(StandChatSnapshot? snapshot) => lastAction switch {
        "stand_check" => snapshot?.Check?.Question ?? "Хочешь узнать результат последней проверки?",
        "stand_profile" => "Продолжим с профилем стенда?",
        "stand_modules" => SuggestModule(snapshot),
        "stand_uptime" => "Могу также посмотреть свежесть пакета или состояние модулей.",
        "stand_test_help" => "Продолжим с выборочной проверкой модуля?",
        null => null,
        _ => "Какое показание или оценку стенда разобрать?"
    };

    public void Leave() => lastAction = null;

    public void RememberSnapshot(StandChatSnapshot? snapshot) => previousReport = snapshot;

    private StandChatSnapshot? ComparablePrevious(StandChatSnapshot? current) =>
        current?.CanCompareWith(previousReport) == true ? previousReport : null;

    private static string DescribeChanges(StandChatSnapshot? current, StandChatSnapshot? previous) {
        string summary = DescribeStand(current, null);
        if (current is null || current.Readings.IsDefaultOrEmpty) return summary;
        if (previous is null) {
            return "В этом диалоге пока нет более раннего состояния этого подключения для сравнения.\n" + summary;
        }

        string[] changes = ChangedReadings(current, previous)
            .Select(pair => pair.Now.Name + ": " + StatusText(pair.Before) + " → " + StatusText(pair.Now)).ToArray();
        string difference = changes.Length == 0
            ? "Статусы источников с прошлого вопроса сохранились."
            : "С прошлого вопроса изменилось: " + string.Join("; ", changes) + ".";
        if (previous.Outcome is not null && current.Outcome is not null && previous.Outcome != current.Outcome)
            difference += "\nРекомендация изменилась: " + previous.Outcome + " → " + current.Outcome + ".";
        return difference + "\n" + summary;
    }

    private static IEnumerable<(StandChatReading Now, StandChatReading Before)> ChangedReadings(
        StandChatSnapshot current, StandChatSnapshot previous) => current.Readings
        .Join(previous.Readings, reading => reading.Source, reading => reading.Source, (now, before) => (Now: now, Before: before))
        .Where(pair => pair.Now.Status != pair.Before.Status);

    private static string DescribeStand(StandChatSnapshot? snapshot, string? source) {
        if (snapshot is null) return "В чат пока не переданы данные стенда.";
        string report = snapshot.Outcome is string outcome ? outcome + " — " + snapshot.Title : snapshot.Title;
        if (snapshot.Mode == "replay" && !snapshot.Readings.IsDefaultOrEmpty) report = "По записи: " + report;
        if (snapshot.Recommendation is string recommendation && recommendation.Length > 0) report += "\n" + recommendation;
        if (snapshot.Readings.IsDefaultOrEmpty) return report;

        StandChatReading? requested = snapshot.Readings.FirstOrDefault(item => item.Source == source)
            ?? snapshot.Modules.FirstOrDefault(item => item.Source == source);
        string readings = requested is not null
            ? requested.Name + " — " + StatusText(requested)
            : string.Join("; ", snapshot.Readings.Select(item => item.Name + " — " + StatusText(item)));
        report += "\nНаблюдения: " + readings + ".";
        if (snapshot.Mode == "live" && snapshot.AgeMs is long age)
            report += "\nВозраст пакета на момент вопроса: " + (age / 1000d).ToString("0.#", CultureInfo.GetCultureInfo("ru-RU")) + " с.";
        return report;
    }

    private static string DescribeCheck(StandChatSnapshot? snapshot) {
        if (snapshot?.Mode == "replay")
            return "Сейчас открыта запись. Для новой проверки подключите стенд.";
        if (snapshot?.Check is not StandChatCheck check)
            return "В этом подключении пока нет проверки. Выберите модуль на вкладке «Стенд».";

        string report = check.Name + " — " + check.Summary;
        if (check.Question is not null) report += "\n" + check.Question + " Ответ можно отметить на вкладке «Стенд».";
        return report;
    }

    private static string DescribeSummary(StandChatSnapshot? snapshot) {
        if (snapshot is null) return "В чат пока не переданы данные стенда.";
        if (snapshot.Readings.IsDefaultOrEmpty) return snapshot.Title + ".";
        if (snapshot.Mode == "live" && snapshot.Outcome == "A1")
            return "Да, по активному профилю стенд работает штатно (A1). От обязательных источников получены свежие данные. "
                + "Видимость изображения OLED и срабатывание реле проверяются отдельно.";

        string prefix = snapshot.Mode == "replay" ? "По записи. " : "";
        string title = snapshot.Outcome is null ? snapshot.Title : snapshot.Outcome + " — " + snapshot.Title;
        return prefix + title + "."
            + (string.IsNullOrEmpty(snapshot.Recommendation) ? "" : "\n" + snapshot.Recommendation);
    }

    private static string DescribeData(StandChatSnapshot? snapshot) {
        if (snapshot is null) return "В чат пока не переданы данные стенда.";
        if (snapshot.Readings.IsDefaultOrEmpty) return "Свежая сводка пока недоступна. " + snapshot.Title + ".";
        return snapshot.Mode == "replay"
            ? "Сейчас в чат передаётся сводка из записи."
            : "Да, в чат передаётся сводка свежей телеметрии со статусами модулей и оценкой по профилю.";
    }

    private static string DescribeModules(StandChatSnapshot? snapshot) {
        if (snapshot is null || snapshot.Modules.IsDefaultOrEmpty) return "Список модулей пока недоступен.";
        return "Модули стенда: " + string.Join(", ", snapshot.Modules.Select(module => module.Name)) + ".";
    }

    private static string DescribeUptime(StandChatSnapshot? snapshot) {
        if (snapshot?.UptimeMs is not ulong uptime)
            return "Время работы ESP32 недоступно. Нужен пакет телеметрии от стенда или запись.";
        string duration = FormatUptime(uptime);
        return snapshot.Mode == "replay"
            ? "По записи на момент пакета ESP32 проработал " + duration + " с последнего запуска."
            : "По последнему пакету ESP32 работает " + duration + " с последнего запуска.";
    }

    private static string FormatUptime(ulong milliseconds) {
        ulong seconds = milliseconds / 1000;
        List<string> parts = new List<string>();
        if (seconds >= 86400) parts.Add((seconds / 86400).ToString(CultureInfo.InvariantCulture) + " д");
        if (seconds % 86400 >= 3600) parts.Add((seconds % 86400 / 3600).ToString(CultureInfo.InvariantCulture) + " ч");
        if (seconds % 3600 >= 60) parts.Add((seconds % 3600 / 60).ToString(CultureInfo.InvariantCulture) + " мин");
        parts.Add((seconds % 60).ToString(CultureInfo.InvariantCulture) + " с");
        return string.Join(" ", parts);
    }

    private static IEnumerable<StandChatReading> ModuleIssues(StandChatSnapshot snapshot) => snapshot.Modules
        .Where(module => module.Status is "error" or "unavailable" or "stale")
        .OrderByDescending(module => snapshot.Readings.Any(reading => reading.Source == module.Source));

    private static string DescribeDiagnosis(StandChatSnapshot? snapshot) {
        if (snapshot is null) return "Для диагностики нужны данные стенда.";
        string[] issues = ModuleIssues(snapshot).Select(module => module.Name + " — " + (module.Detail ?? StatusText(module))).ToArray();
        if (issues.Length == 0) return DescribeSummary(snapshot);

        string source = snapshot.Mode == "replay" ? "Замечания по записи" : "Замечания по последней телеметрии";
        string result = source + "\n" + string.Join("\n", issues.Select(issue => "• " + issue));
        if (snapshot.Outcome is string outcome) result += "\nОценка приложения — " + outcome + ".";
        return result;
    }

    private static string SuggestModule(StandChatSnapshot? snapshot) {
        StandChatReading? issue = snapshot is null ? null : ModuleIssues(snapshot).FirstOrDefault();
        return issue is null
            ? "Можно начать с OLED или посмотреть, что передаёт DHT11."
            : "Можно начать с " + issue.Name + ". В сводке отмечено: " + (issue.Detail ?? StatusText(issue)) + ".";
    }

    private static string DescribeTestHelp(StandChatSnapshot? snapshot) {
        if (snapshot?.Mode != "live") return "Для проверки подключи устройство на вкладке «Стенд».";
        if (snapshot.Check is { Phase: "starting" or "machine" or "answer" or "finishing" }) return DescribeCheck(snapshot);
        return "Давай начнём с OLED. На вкладке «Стенд» найди карточку OLED и нажми «Проверить», затем «Начать проверку / окно». "
            + "В чате можно спросить «Что сейчас проверяем?».";
    }

    private static string DescribeProfile(StandChatSnapshot? snapshot) {
        if (snapshot is null) return "Сведения о профиле стенда пока недоступны.";
        if (snapshot.Profile is not StandChatProfile profile)
            return snapshot.ProfileLoading
                ? "Профиль стенда загружается."
                : "Профиль стенда пока не загружен. Его можно загрузить на вкладке «Стенд».";

        string context = (snapshot.Mode, profile.MatchesSource) switch {
            ("offline", _) => "Стенд отключён.",
            ("replay", true) => "Профиль соответствует данным записи.",
            ("replay", false) => "Профиль не соответствует данным записи.",
            ("replay", null) => "Для сверки нужен пакет из записи.",
            (_, true) => "Профиль соответствует данным подключённого стенда.",
            (_, false) => "Профиль не соответствует данным подключённого стенда.",
            _ => "Для сверки со стендом нужна свежая телеметрия."
        };
        return "Загружен профиль «" + profile.Title + "», версия " + profile.Version + ". " + context;
    }

    private static string StatusText(StandChatReading reading) => reading.Status switch {
        "ok" => "данные получены",
        "error" => reading.Source == "dht11" ? "ошибка чтения" : "ошибка",
        "unavailable" => "нет ответа",
        "stale" => "данные устарели",
        "not_polled" => "ещё не опрошен",
        "disabled" => "отключён в профиле опроса",
        _ => "состояние неизвестно"
    };
}
