using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace TodoGraph.Api.Applications;

public static class ApplicationPanelDraftPolicy
{
    public static bool IsActive(string status) => status is "DraftQueued" or "Editing" or "Reporting" or "Ready";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    public static string Write(ApplicationPanelDefinition definition) => JsonSerializer.Serialize(definition, Json);
    public static string Hash(string source) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    public static ApplicationPanelDefinition Parse(string source)
    {
        var definition = JsonSerializer.Deserialize<ApplicationPanelDefinition>(source, Json) ?? throw new ArgumentException("Нет кандидата панели.");
        // Candidates are complete documents, not a legacy partial-writer request. Never silently drop HTTP checks.
        if (definition.Checks is null) throw new ArgumentException("В кандидате явно укажите checks; сохраните существующие проверки либо задайте пустой массив для удаления.");
        definition.Validate();
        return definition;
    }
    public static ApplicationPanelDefinition Read(string source, ApplicationProfile profile) => Parse(source).Resolve(profile);
}
