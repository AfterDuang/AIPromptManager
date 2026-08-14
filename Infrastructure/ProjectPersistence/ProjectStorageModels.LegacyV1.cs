using System;
using System.Text.Json.Serialization;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal enum LegacyProjectWorkspaceStageV1
{
    Brief = 0,
    ScriptDraft = 1,
    ShotDraft = 2,
    ImagePromptsReady = 3
}

internal sealed class LegacyProjectDocumentV1
{
    [JsonRequired]
    public int SchemaVersion { get; set; }

    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public string Name { get; set; } = string.Empty;

    [JsonRequired]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [JsonRequired]
    public DateTimeOffset UpdatedAtUtc { get; set; }

    [JsonRequired]
    public LegacyStoredWorkspaceDocumentV1 Workspace { get; set; } = new();
}

internal sealed class LegacyStoredWorkspaceDocumentV1
{
    [JsonRequired]
    public LegacyProjectWorkspaceStageV1 Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public LegacyStoredScriptDocumentV1? Script { get; set; }

    [JsonRequired]
    public LegacyStoredShotDocumentV1[] Shots { get; set; } = [];

    [JsonRequired]
    public LegacyStoredImagePromptDocumentV1[] ImagePrompts { get; set; } = [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreShotsFrozen { get; set; }
}

internal sealed class LegacyStoredScriptDocumentV1
{
    [JsonRequired]
    public string Title { get; set; } = string.Empty;

    [JsonRequired]
    public int DurationSeconds { get; set; }

    [JsonRequired]
    public string Content { get; set; } = string.Empty;
}

internal sealed class LegacyStoredShotDocumentV1
{
    [JsonRequired]
    public int Sequence { get; set; }

    [JsonRequired]
    public string TimeRange { get; set; } = string.Empty;

    [JsonRequired]
    public string Description { get; set; } = string.Empty;

    [JsonRequired]
    public string Prompt { get; set; } = string.Empty;
}

internal sealed class LegacyStoredImagePromptDocumentV1
{
    [JsonRequired]
    public int Sequence { get; set; }

    [JsonRequired]
    public int SourceShotSequence { get; set; }

    [JsonRequired]
    public string Title { get; set; } = string.Empty;

    [JsonRequired]
    public string Prompt { get; set; } = string.Empty;
}
