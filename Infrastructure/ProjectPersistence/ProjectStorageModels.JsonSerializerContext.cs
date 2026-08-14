using System;
using System.Text.Json.Serialization;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ProjectDocument))]
[JsonSerializable(typeof(LegacyProjectDocumentV5))]
[JsonSerializable(typeof(LegacyProjectDocumentV4))]
[JsonSerializable(typeof(LegacyProjectDocumentV3))]
[JsonSerializable(typeof(LegacyProjectDocumentV2))]
[JsonSerializable(typeof(LegacyProjectDocumentV1))]
internal partial class ProjectJsonSerializerContext : JsonSerializerContext
{
}
