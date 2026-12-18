using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using IotExpertApp.Models.Telemetry;
using IotExpertApp.Services.Coursework;
using IotExpertApp.Services.Telemetry;

namespace IotExpertApp.ConsoleUI;

internal static class StandObservationChecks {
    internal static void Run(CourseworkEngine engine) {
        var source = new SyntheticSource();
        var receiver = new TelemetryReceiverService(new ObservationStore(), (_, _) => source);
        var packet = JsonNode.Parse(ReceiverChecks.CreateSyntheticPacket())!.AsObject();
        var dht = packet["observations"]!.AsArray().Single(o => (string?)o!["source_id"] == "dht11")!;

        ReceiverState Feed(int sequence, bool damaged = false) {
            packet["sequence"] = sequence;
            long logs = receiver.GetState().Logs;
            // Метка после кадра позволяет дождаться его обработки, в том числе при ошибке разбора.
            source.Lines.Add((damaged ? "{broken}" : packet.ToJsonString()) + "\nmarker\n");
            if (!SpinWait.SpinUntil(() => receiver.GetState().Logs > logs, 3000))
                throw new InvalidOperationException("Приёмник не обработал учебный кадр.");
            return receiver.GetState();
        }
        void Expect(ReceiverState state, string expected, int ageMs = 0) {
            var findings = StandObservationMapping.Map(state, TimeSpan.FromMilliseconds(ageMs));
            string actual = string.Join(",", findings.Select(f => engine.Run(f.Answers).RuleId));
            if (actual != expected) throw new InvalidOperationException($"Телеметрия: ожидалось [{expected}], получено [{actual}].");
        }

        try {
            receiver.StartSerialAsync("synthetic").GetAwaiter().GetResult();
            Expect(receiver.GetState(), "");
            var first = Feed(1);
            Expect(first, "CW-10", 10_000);
            Expect(first, "CW-03", 10_001);
            Expect(first with { IsSerial = false }, "");
            Expect(Feed(2, damaged: true), "CW-04", 10_001);
            Expect(Feed(3), "CW-05,CW-10");
            Expect(Feed(4), "CW-10");

            packet["uptime_ms"] = 300;
            dht["status"] = "error";
            dht["error_detail"] = "synthetic_timeout";
            dht["last_attempt_ms"] = 200;
            dht["attempt_count"] = 2;
            dht["consecutive_errors"] = 1;
            var failed = Feed(5);
            Expect(failed, "CW-07,CW-10", 9900);
            Expect(failed, "CW-10", 9901);
            dht["last_attempt_ms"] = 300;
            dht["attempt_count"] = 3;
            dht["consecutive_errors"] = 2;
            Expect(Feed(6), "CW-08,CW-10");

            packet["boot_id"] = new string('b', 32);
            dht["last_success_ms"] = null;
            dht["values"] = null;
            dht["attempt_count"] = 1;
            dht["consecutive_errors"] = 1;
            Expect(Feed(1), "CW-11,CW-06,CW-10");
            Expect(Feed(2, damaged: true), "CW-04");
            receiver.StopAsync().GetAwaiter().GetResult();
            Expect(receiver.GetState(), "");
            source = new SyntheticSource();
            receiver.StartSerialAsync("synthetic").GetAwaiter().GetResult();
            var reset = receiver.GetState();
            if (reset.PreviousPacket is not null || reset.InvalidAfterLastPacket || reset.Snapshot is not null)
                throw new InvalidOperationException("Новый сеанс унаследовал историю предыдущего.");
            Expect(Feed(5), "CW-06,CW-10");
        }
        finally { receiver.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        Console.WriteLine("Телеметрия → дерево: проверены CW-03…08, CW-10, CW-11 и смена сеанса на искусственном потоке.");
    }

    private sealed class SyntheticSource : ITelemetryByteSource {
        public BlockingCollection<string> Lines { get; } = new();
        public int Read(byte[] buffer) => Lines.TryTake(out var line, 10)
            ? Encoding.UTF8.GetBytes(line, buffer) : throw new TimeoutException();
        public void Dispose() => Lines.Dispose();
    }
}
