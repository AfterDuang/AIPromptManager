using System;
using System.Text.Json.Serialization;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal enum LegacyProjectWorkspaceStageV2
{
    Brief = 0,
    ScriptDraft = 1,
    ShotDraft = 2,
    ReferenceAssetsReady = 3
}

internal enum LegacyReferenceAssetKindV2
{
    Character = 0,
    Outfit = 1,
    Prop = 2,
    Location = 3,
    Vehicle = 4,
    Creature = 5,
    Graphic = 6,
    VisualStyle = 7,
    Other = 8
}

internal sealed class LegacyProjectDocumentV2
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
    public LegacyStoredWorkspaceDocumentV2 Workspace { get; set; } = new();
}

internal sealed class LegacyStoredWorkspaceDocumentV2
{
    [JsonRequired]
    public LegacyProjectWorkspaceStageV2 Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public LegacyStoredScriptDocumentV2? Script { get; set; }

    [JsonRequired]
    public LegacyStoredShotDocumentV2[] Shots { get; set; } = [];

    [JsonRequired]
    public LegacyStoredReferenceAssetDocumentV2[] ReferenceAssets { get; set; } = [];

    [JsonRequired]
    public LegacyStoredShotImagePromptDocumentV2[] LegacyShotImagePrompts { get; set; } = [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreShotsFrozen { get; set; }
}

internal sealed class LegacyStoredScriptDocumentV2
{
    [JsonRequired]
    public string Title { get; set; } = string.Empty;

    [JsonRequired]
    public int DurationSeconds { get; set; }

    [JsonRequired]
    public string Content { get; set; } = string.Empty;
}

internal sealed class LegacyStoredShotDocumentV2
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

internal sealed class LegacyStoredReferenceAssetDocumentV2
{
    [JsonRequired]
    public int Sequence { get; set; }

    [JsonRequired]
    public LegacyReferenceAssetKindV2 Kind { get; set; }

    [JsonRequired]
    public string Name { get; set; } = string.Empty;

    [JsonRequired]
    public string Description { get; set; } = string.Empty;

    [JsonRequired]
    public int[] SourceShotSequences { get; set; } = [];

    [JsonRequired]
    public string Prompt { get; set; } = string.Empty;
}

internal sealed class LegacyStoredShotImagePromptDocumentV2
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
