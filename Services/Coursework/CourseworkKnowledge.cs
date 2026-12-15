using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IotExpertApp.Models.Knowledge;
using IotExpertApp.Services.Knowledge;

namespace IotExpertApp.Services.Coursework;

internal sealed record CourseworkKnowledge(string Root, ImmutableDictionary<string, CourseworkNode> Nodes,
    ImmutableDictionary<string, CourseworkLeaf> Leaves, KnowledgeBase ProductionBase) {
    internal const string OutcomeFactId = "outcome";

    internal static CourseworkKnowledge Load(string path) {
        byte[] bytes = KnowledgeJson.ReadBounded(path);
        try {
            using JsonDocument document = KnowledgeJson.Parse(bytes);
            return Read(document.RootElement, bytes);
        }
        catch (Exception exception) when (exception is JsonException or DecoderFallbackException) {
            throw new InvalidDataException($"Не удалось разобрать дерево курсовой «{path}». {exception.Message}", exception);
        }
    }

    private static CourseworkKnowledge Read(JsonElement tree, byte[] bytes) {
        KnowledgeJson.Shape(tree, "дерево курсовой", new[] { "schemaVersion", "id", "version", "root", "nodes", "leaves" });
        JsonElement version = tree.GetProperty("schemaVersion");
        KnowledgeJson.Require(version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int schema) && schema == 1,
            "schemaVersion дерева курсовой должна быть 1.");
        string id = KnowledgeJson.Id(tree.GetProperty("id"), "дерево.id");
        string modelVersion = KnowledgeJson.Text(tree.GetProperty("version"), "дерево.version");
        string root = KnowledgeJson.Id(tree.GetProperty("root"), "дерево.root");

        var nodes = ImmutableDictionary.CreateBuilder<string, CourseworkNode>(StringComparer.Ordinal);
        foreach (JsonElement item in Items(tree.GetProperty("nodes"), "nodes", 127)) {
            CourseworkNode node = ReadNode(item);
            KnowledgeJson.Require(node.Id != OutcomeFactId, $"Узел «{node.Id}» использует имя целевого факта.");
            KnowledgeJson.Require(nodes.TryAdd(node.Id, node), $"Повтор узла «{node.Id}».");
        }
        KnowledgeJson.Require(nodes.ContainsKey(root), $"Корень «{root}» должен ссылаться на узел.");

        var leaves = ImmutableDictionary.CreateBuilder<string, CourseworkLeaf>(StringComparer.Ordinal);
        var recommendationTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var recommendationActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in Items(tree.GetProperty("leaves"), "leaves", 128)) {
            CourseworkLeaf leaf = ReadLeaf(item);
            KnowledgeJson.Require(!nodes.ContainsKey(leaf.Id) && leaves.TryAdd(leaf.Id, leaf),
                $"Повтор идентификатора «{leaf.Id}» в дереве.");
            if (leaf.Kind == "recommendation") {
                KnowledgeJson.Require(recommendationTitles.Add(leaf.Title.Trim()),
                    $"Повтор заголовка рекомендации «{leaf.Id}».");
                KnowledgeJson.Require(recommendationActions.Add(leaf.Action.Trim()),
                    $"Повтор действия рекомендации «{leaf.Id}».");
            }
        }

        var facts = ImmutableDictionary.CreateBuilder<string, FactDefinition>(StringComparer.Ordinal);
        foreach (CourseworkNode node in nodes.Values)
            facts.Add(node.Id, new FactDefinition(node.Id, node.Frame, FactType.Enum, FactRole.Input,
                node.Options.Select(option => option.Value).ToImmutableArray(), null, null, node.Question));
        facts.Add(OutcomeFactId, new FactDefinition(OutcomeFactId, "Исход консультации", FactType.Enum, FactRole.Goal,
            leaves.Keys.OrderBy(value => value, StringComparer.Ordinal).ToImmutableArray(), null, null, null));

        var rules = ImmutableArray.CreateBuilder<KnowledgeRule>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var ancestors = new HashSet<string>(StringComparer.Ordinal);
        Visit(root, ImmutableArray<Condition>.Empty);
        KnowledgeJson.Require(visited.Count == nodes.Count + leaves.Count,
            "Недостижимые элементы дерева: " + string.Join(", ",
                nodes.Keys.Concat(leaves.Keys).Where(key => !visited.Contains(key)).OrderBy(key => key, StringComparer.Ordinal)));
        KnowledgeBase productionBase = new KnowledgeBase(1, id, modelVersion,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), false, facts.ToImmutable(), rules.ToImmutable());
        return new CourseworkKnowledge(root, nodes.ToImmutable(), leaves.ToImmutable(), productionBase);

        // На каждом ребре записывается равенство слота. В лист попадает конъюнкция всех ребер его единственного пути.
        void Visit(string target, ImmutableArray<Condition> conditions) {
            KnowledgeJson.Require(!ancestors.Contains(target), $"Цикл дерева через «{target}».");
            KnowledgeJson.Require(visited.Add(target), $"Элемент «{target}» достижим несколькими путями.");
            if (leaves.TryGetValue(target, out CourseworkLeaf? leaf)) {
                rules.Add(new KnowledgeRule(leaf.Id, leaf.Title, 0, new AllCondition(conditions),
                    ImmutableArray.Create(new Conclusion(OutcomeFactId, new KnowledgeValue(FactType.Enum, leaf.Id))),
                    leaf.Why, leaf.Source ?? "Учебная модель ESP32"));
                return;
            }
            if (!nodes.TryGetValue(target, out CourseworkNode? node))
                throw new InvalidDataException($"Ребро дерева ссылается на отсутствующий элемент «{target}».");
            ancestors.Add(target);
            foreach (CourseworkOption option in node.Options)
                Visit(option.Next, conditions.Add(new ComparisonCondition(node.Id, "eq", new KnowledgeValue(FactType.Enum, option.Value))));
            ancestors.Remove(target);
        }
    }

    private static CourseworkNode ReadNode(JsonElement item) {
        KnowledgeJson.Shape(item, "узел", new[] { "id", "frame", "question", "options" });
        string id = KnowledgeJson.Id(item.GetProperty("id"), "узел.id");
        string frame = KnowledgeJson.Text(item.GetProperty("frame"), id + ".frame");
        string question = KnowledgeJson.Text(item.GetProperty("question"), id + ".question");
        var options = ImmutableArray.CreateBuilder<CourseworkOption>();
        var values = new HashSet<string>(StringComparer.Ordinal);
        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in Items(item.GetProperty("options"), id + ".options", 128)) {
            KnowledgeJson.Shape(entry, id + ".option", new[] { "value", "label", "next" });
            string value = KnowledgeJson.Id(entry.GetProperty("value"), id + ".option.value");
            string label = KnowledgeJson.Text(entry.GetProperty("label"), id + ".option.label");
            string next = KnowledgeJson.Id(entry.GetProperty("next"), id + ".option.next");
            KnowledgeJson.Require(values.Add(value), $"Повтор значения «{value}» в узле «{id}».");
            KnowledgeJson.Require(labels.Add(label), $"Повтор подписи ответа в узле «{id}».");
            options.Add(new CourseworkOption(value, label, next));
        }
        return new CourseworkNode(id, frame, question, options.ToImmutable());
    }

    private static CourseworkLeaf ReadLeaf(JsonElement item) {
        KnowledgeJson.Shape(item, "лист", new[] { "id", "kind", "title", "action", "why" }, "source");
        string id = KnowledgeJson.Id(item.GetProperty("id"), "лист.id");
        string kind = KnowledgeJson.Text(item.GetProperty("kind"), id + ".kind");
        KnowledgeJson.Require(kind is "recommendation" or "clarification" or "refusal" or "conflict",
            $"Неизвестный вид исхода «{kind}» в листе «{id}».");
        string? source = item.TryGetProperty("source", out JsonElement reference)
            ? KnowledgeJson.Text(reference, id + ".source")
            : null;
        KnowledgeJson.Require(kind != "recommendation" || source is not null, $"У рекомендации «{id}» отсутствует источник.");
        return new CourseworkLeaf(id, kind, KnowledgeJson.Text(item.GetProperty("title"), id + ".title"),
            KnowledgeJson.Text(item.GetProperty("action"), id + ".action"),
            KnowledgeJson.Text(item.GetProperty("why"), id + ".why"), source);
    }

    private static JsonElement.ArrayEnumerator Items(JsonElement element, string name, int maximum) {
        KnowledgeJson.Require(element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0
            && element.GetArrayLength() <= maximum, $"«{name}» должен быть массивом из 1–{maximum} элементов.");
        return element.EnumerateArray();
    }
}
