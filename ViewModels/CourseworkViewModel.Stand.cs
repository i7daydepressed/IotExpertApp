using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using IotExpertApp.Models.Checks;
using IotExpertApp.Models.Live;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Coursework;

namespace IotExpertApp.ViewModels;

public sealed partial class CourseworkViewModel {
    // Отдельная сессия: обновление телеметрии не меняет список ручных ответов.
    internal StandFeed Feed { get; private set; } = StandFeed.Offline;
    internal StandDecision? Selection { get; private set; }
    internal bool IsStand { get; private set; }
    private string? dismissedCheck;
    private bool history;
    internal bool IsHistory => IsStand && Selection is not null && history;
    internal StandDecision? LatestCheck => Feed.ActiveSource is null && !Feed.History.IsEmpty &&
        Feed.History[0].Key != dismissedCheck
            ? Feed.Decisions.FirstOrDefault(item => item.Key == Feed.History[0].Key)
            : null;

    // Когда выбрана другая карточка, под ней не должно быть ссылки на предыдущий тест.
    internal void HideCheckShortcut() {
        dismissedCheck = Feed.History.FirstOrDefault()?.Key;
        OnPropertyChanged(nameof(LatestCheck));
    }

    internal bool IsDemo => Selection?.Key == "demo:oled";

    internal void UpdateStand(ReceiverState state, DeviceProfile? profile, ImmutableArray<GuidedCheckResult> checks, TimeSpan age) {
        if (engine is null) return;
        StandFeed next;
        try {
            next = StandDiagnostics.Read(engine, state, profile, checks, age, Feed);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or JsonException) {
            next = new("Не удалось сопоставить показания с деревом. " + ex.Message, state.Running && state.IsSerial, []);
        }

        // Не пересоздаём панели и прокрутку на каждом тике при тех же фактах.
        if (Feed.Connected == next.Connected && Feed.Status == next.Status && Feed.ActiveSource == next.ActiveSource &&
            SameItems(Feed.Decisions, next.Decisions) && SameItems(Feed.History, next.History)) return;
        bool completed = !next.History.IsEmpty && next.History[0].Key != Feed.History.FirstOrDefault()?.Key;
        Feed = next;
        OnPropertyChanged(nameof(Feed));
        if (!IsStand) {
            if (completed && !HasRoute) OpenStand();
            return;
        }

        if (IsDemo && !Feed.Connected) return;
        if (IsHistory && Feed.History.FirstOrDefault(item => item.Key == Selection!.Key) is { } entry) {
            if (!SameDecision(entry, Selection!)) OpenHistory(entry.Key);
            return;
        }
        // Остальные модули могут обновляться независимо от выбранной строки.
        var selected = Feed.Decisions.FirstOrDefault(item => item.Key == Selection?.Key);
        if (selected is null && Selection?.ModuleId is { } module)
            selected = Feed.Decisions.FirstOrDefault(item => item.ModuleId == module);
        if (selected is not null && Selection is not null && !IsHistory && SameDecision(selected, Selection)) return;
        OpenStand(selected?.Key);
    }

    private static bool SameItems(ImmutableArray<StandDecision> left, ImmutableArray<StandDecision> right) {
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
            if (!SameDecision(left[i], right[i])) return false;
        return true;
    }

    private static bool SameDecision(StandDecision a, StandDecision b) =>
        ReferenceEquals(a, b) || (a.Key == b.Key && a.ModuleId == b.ModuleId && a.Source == b.Source &&
            a.Caption == b.Caption && a.Finding.Title == b.Finding.Title && a.Finding.Message == b.Finding.Message &&
            a.Finding.Answers.SequenceEqual(b.Finding.Answers));

    internal void OpenStand(string? key = null) {
        IsStand = true;
        history = false;
        Selection = Feed.Decisions.FirstOrDefault(item => item.Key == key) ?? Feed.Decisions.FirstOrDefault();
        Refresh();
    }

    internal void OpenHistory(string key) {
        if (Feed.History.FirstOrDefault(item => item.Key == key) is not { } entry) return;
        IsStand = true;
        history = true;
        Selection = entry;
        Refresh();
    }

    internal void OpenManual() {
        IsStand = false;
        Selection = null;
        Refresh();
    }

    internal void OledDemo(string answer) {
        if (Feed.Connected) { OpenStand(); return; }
        try {
            engine ??= CourseworkEngine.LoadDefault();
            Selection = StandDiagnostics.OledExample(engine, answer);
            history = false;
            IsStand = true;
            Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or InvalidOperationException or ArgumentException) {
            ShowError("Учебная проверка недоступна. " + ex.Message);
        }
    }
}
