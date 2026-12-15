using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

/// <summary>A lossless Markdown authoring format; reserved marker lines delimit otherwise ordinary Markdown.</summary>
public static class ProcessTextCodec
{
    public const int MaxSourceBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Regex Marker = new(@"^<!-- todograph:(process|prompt|block|stage|before|instructions|after|criteria|end)(?: (.+))? -->\r?$", RegexOptions.Multiline);
    private sealed record Profile(string? Model, string? Variant)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? StartStageId { get; init; }
    }
    private sealed record BlockHeader(Guid Id);
    private sealed record StageHeader(Guid Id, string? Model, string? Variant, ProcessStageRole Role,
        ProcessStageBackwardLink? BackwardLink, ProcessStageWorkflow? Workflow)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<ProcessStageRule>? Rules { get; init; }
    }
    private sealed record Section(string Kind, string? Metadata, string Text);

    public static string Write(Process process) => Write(ProcessDefinition.From(process));
    public static string Write(ProcessDefinition definition)
    {
        var text = new StringBuilder();
        void Mark(string kind, object? metadata = null) => text.Append("<!-- todograph:").Append(kind)
            .Append(metadata is null ? "" : " " + JsonSerializer.Serialize(metadata, Json)).AppendLine(" -->");
        void Body(string? value)
        {
            if (value?.Contains("<!-- todograph:", StringComparison.Ordinal) == true)
                throw new ArgumentException("Метки <!-- todograph: зарезервированы форматом процесса.");
            text.AppendLine(value?.Trim() ?? "").AppendLine();
        }
        Mark("process", new Profile(definition.Model, definition.Variant) { StartStageId = definition.StartStageId });
        Body("# " + definition.Name);
        Mark("prompt"); Body(definition.Prompt);
        foreach (var block in definition.Blocks)
        {
            Mark("block", new BlockHeader(block.Id));
            foreach (var stage in block.Stages)
            {
                Mark("stage", new StageHeader(stage.Id, stage.Model, stage.Variant, stage.Role, stage.BackwardLink, stage.Workflow)
                { Rules = stage.Rules.Count == 0 ? null : stage.Rules });
                Body("### " + stage.Title);
                if (stage.BeforeInstructions is not null) { Mark("before"); Body(stage.BeforeInstructions); }
                Mark("instructions"); Body(stage.Instructions);
                if (stage.AfterInstructions is not null) { Mark("after"); Body(stage.AfterInstructions); }
                Mark("criteria"); Body(stage.CompletionCriteria);
            }
        }
        Mark("end");
        var result = text.ToString().Replace("\r\n", "\n");
        if (Encoding.UTF8.GetByteCount(result) > MaxSourceBytes) throw new ArgumentException("Описание процесса превышает 512 КБ.");
        return result;
    }

    public static ProcessDefinition Read(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || Encoding.UTF8.GetByteCount(source) > MaxSourceBytes)
            throw new ArgumentException("Описание процесса должно содержать текст размером до 512 КБ.");
        source = source.Replace("\r\n", "\n").Trim();
        var matches = Marker.Matches(source).Cast<Match>().ToArray();
        if (matches.Length == 0 || matches[0].Index != 0 ||
            Regex.Matches(source, "<!-- todograph:").Count != matches.Length)
            throw new ArgumentException("Неверные служебные метки описания процесса.");
        var sections = matches.Select((match, index) => new Section(match.Groups[1].Value,
            match.Groups[2].Success ? match.Groups[2].Value : null,
            source[(match.Index + match.Length)..(index + 1 < matches.Length ? matches[index + 1].Index : source.Length)].Trim())).ToArray();
        var cursor = 0;
        Section Take(string kind)
        {
            if (cursor >= sections.Length || sections[cursor].Kind != kind)
                throw new ArgumentException($"Ожидается метка todograph:{kind}.");
            var section = sections[cursor++];
            if (kind is "prompt" or "before" or "instructions" or "after" or "criteria" or "end" && section.Metadata is not null)
                throw new ArgumentException($"Метка {kind} не принимает метаданные.");
            return section;
        }
        T Metadata<T>(Section section)
        {
            try { return JsonSerializer.Deserialize<T>(section.Metadata ?? "", Json) ?? throw new JsonException(); }
            catch (JsonException error) { throw new ArgumentException($"Неверные JSON-метаданные {section.Kind}.", error); }
        }
        static string Heading(string value, string prefix)
        {
            if (!value.StartsWith(prefix, StringComparison.Ordinal) || value.Contains('\n') || string.IsNullOrWhiteSpace(value[prefix.Length..]))
                throw new ArgumentException($"Название должно быть одной строкой с префиксом «{prefix}».");
            return value[prefix.Length..].Trim();
        }
        var header = Take("process");
        var profile = Metadata<Profile>(header);
        var name = Heading(header.Text, "# ");
        var prompt = Take("prompt").Text;
        var blocks = new List<ProcessBlockDefinition>();
        while (cursor < sections.Length && sections[cursor].Kind == "block")
        {
            var block = Take("block");
            if (block.Text.Length != 0) throw new ArgumentException("Текст блока должен находиться внутри его этапов.");
            var blockHeader = Metadata<BlockHeader>(block);
            var stages = new List<ProcessStageDefinition>();
            while (cursor < sections.Length && sections[cursor].Kind == "stage")
            {
                var stage = Take("stage");
                var settings = Metadata<StageHeader>(stage);
                var before = cursor < sections.Length && sections[cursor].Kind == "before" ? Take("before").Text : null;
                var instructions = Take("instructions").Text;
                var after = cursor < sections.Length && sections[cursor].Kind == "after" ? Take("after").Text : null;
                var criteria = Take("criteria").Text;
                stages.Add(new(settings.Id, Heading(stage.Text, "### "), instructions, criteria.Length == 0 ? null : criteria,
                    settings.Model, settings.Variant, settings.Role, settings.BackwardLink, settings.Workflow)
                { Rules = ProcessStageRules.Copy(settings.Rules ?? []), BeforeInstructions = string.IsNullOrEmpty(before) ? null : before,
                    AfterInstructions = string.IsNullOrEmpty(after) ? null : after });
            }
            blocks.Add(new(blockHeader.Id, stages));
        }
        if (Take("end").Text.Length != 0 || cursor != sections.Length) throw new ArgumentException("Лишний текст после конца процесса.");
        var definition = new ProcessDefinition(name, profile.Model, profile.Variant, prompt.Length == 0 ? null : prompt, blocks)
            { StartStageId = profile.StartStageId };
        // Reuse the exact executable domain invariants before accepting text or asking AI to revise it.
        var validation = Process.Create("validation", "validation");
        validation.ApplyDefinition(definition);
        return definition;
    }
}
