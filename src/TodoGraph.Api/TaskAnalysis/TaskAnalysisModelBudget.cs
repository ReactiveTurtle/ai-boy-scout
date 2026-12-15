using System.Text;
using System.Text.Json;

namespace TodoGraph.Api.TaskAnalysis;

/// <summary>Not an estimated tokenizer. UTF-8 bytes bound byte-level OpenAI text tokens conservatively.</summary>
public static class TaskAnalysisModelBudget
{
    public static void Demand(JsonElement catalog, string model, string input, string contract)
    {
        try { DemandCore(catalog, model, input, contract); }
        catch (Exception error) when (error is KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("Каталог модели не содержит корректный token budget; крупный пакет не отправлен.", error); }
    }

    private static void DemandCore(JsonElement catalog, string model, string input, string contract)
    {
        var separator = model.IndexOf('/');
        if (separator < 1 || model[..separator] != "openai")
            throw new InvalidDataException("Для крупных пакетов не подтверждён безопасный token budget этой модели. Выводы и очередь сохранены.");
        var matches = catalog.GetProperty("data").EnumerateArray().Where(item =>
            item.GetProperty("providerID").GetString() == model[..separator] && item.GetProperty("id").GetString() == model[(separator + 1)..]).ToArray();
        if (matches.Length != 1 || !matches[0].GetProperty("enabled").GetBoolean() || matches[0].GetProperty("status").GetString() != "active")
            throw new InvalidDataException("Настроенная модель недоступна в текущем каталоге; крупный пакет не отправлен.");
        if (!matches[0].TryGetProperty("limit", out var limit) || !Positive(limit, "context", out var context) ||
            !Positive(limit, "input", out var maximumInput) || !Positive(limit, "output", out var output))
            throw new InvalidDataException("Каталог модели не сообщает полный context/input/output budget; крупный пакет не отправлен.");
        var upperBound = (long)Encoding.UTF8.GetByteCount(input) + Encoding.UTF8.GetByteCount(contract) + 16384;
        if (upperBound > maximumInput || upperBound + output > context)
            throw new InvalidDataException($"Крупный пакет не помещается в консервативный budget модели: верхняя граница входа {upperBound}, input {maximumInput}, context {context}, резерв ответа {output}. Данные не обрезаны.");
    }

    private static bool Positive(JsonElement root, string name, out long value)
    { value = 0; return root.TryGetProperty(name, out var item) && item.TryGetInt64(out value) && value > 0; }
}
