using System.Text.Json.Serialization;

namespace AIPromptManager.Providers.Storage;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(ProviderSettingsDocument))]
[JsonSerializable(typeof(LegacyProviderSettingsDocumentV2))]
[JsonSerializable(typeof(LegacyProviderSettingsDocumentV1))]
internal sealed partial class ProviderSettingsJsonContext : JsonSerializerContext
{
}
