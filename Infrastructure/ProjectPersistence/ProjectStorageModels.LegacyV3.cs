using System;
using System.Text.Json.Serialization;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal enum LegacyProjectWorkspaceStageV3
{
    Brief = 0,
    ScriptDraft = 1,
    ShotDraft = 2,
    ReferenceAssetsReady = 3
}

internal sealed class LegacyProjectDocumentV3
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
    public LegacyStoredWorkspaceDocumentV3 Workspace { get; set; } = new();
}

internal sealed class LegacyStoredWorkspaceDocumentV3
{
    [JsonRequired]
    public LegacyProjectWorkspaceStageV3 Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public LegacyStoredScriptDocumentV3? Script { get; set; }

    [JsonRequired]
    public LegacyStoredShotDocumentV3[] Shots { get; set; } = [];

    [JsonRequired]
    public LegacyStoredReferenceAssetDocumentV3[] ReferenceAssets { get; set; } =
        [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreShotsFrozen { get; set; }
}

internal sealed class LegacyStoredScriptDocumentV3
{
    [JsonRequired]
    public string Title { get; set; } = string.Empty;

    [JsonRequired]
    public int DurationSeconds { get; set; }

    [JsonRequired]
    public string Content { get; set; } = string.Empty;
}

internal sealed class LegacyStoredShotDocumentV3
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

internal sealed class LegacyStoredReferenceAssetDocumentV3
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public int Sequence { get; set; }

    [JsonRequired]
    public ReferenceAssetKind Kind { get; set; }

    [JsonRequired]
    public string Name { get; set; } = string.Empty;

    [JsonRequired]
    public string Description { get; set; } = string.Empty;

    [JsonRequired]
    public int[] SourceShotSequences { get; set; } = [];

    [JsonRequired]
    public string Prompt { get; set; } = string.Empty;

    [JsonRequired]
    public LegacyStoredReferenceImageDocumentV3[] ReferenceImages { get; set; } =
        [];
}

internal sealed class LegacyStoredReferenceImageDocumentV3
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public string FileName { get; set; } = string.Empty;

    [JsonRequired]
    public string RelativePath { get; set; } = string.Empty;

    [JsonRequired]
    public long SizeBytes { get; set; }
}
