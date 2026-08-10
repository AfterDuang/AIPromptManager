using System;
using System.Text.Json.Serialization;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal sealed class ProjectDocument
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
    public StoredWorkspaceDocument Workspace { get; set; } = new();

    [JsonRequired]
    public StoredProjectAgentConversationDocument AgentConversation { get; set; } =
        new();
}

internal sealed class StoredWorkspaceDocument
{
    [JsonRequired]
    public ProjectWorkspaceStage Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public StoredScriptDocument? Script { get; set; }

    [JsonRequired]
    public StoredShotDocument[] Shots { get; set; } = [];

    [JsonRequired]
    public StoredReferenceAssetDocument[] ReferenceAssets { get; set; } = [];

    [JsonRequired]
    public int? MaxVideoGenerationDurationSeconds { get; set; }

    [JsonRequired]
    public StoredSegmentDocument[] Segments { get; set; } = [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreReferenceAssetsFrozen { get; set; }

    [JsonRequired]
    public bool AreShotsFrozen { get; set; }

    [JsonRequired]
    public long WorkspaceRevision { get; set; }
}

internal sealed class StoredScriptDocument
{
    [JsonRequired]
    public string Title { get; set; } = string.Empty;

    [JsonRequired]
    public int DurationSeconds { get; set; }

    [JsonRequired]
    public string Content { get; set; } = string.Empty;
}

internal sealed class StoredShotDocument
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

internal sealed class StoredReferenceAssetDocument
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
    public StoredReferenceImageDocument[] ReferenceImages { get; set; } = [];
}

internal sealed class StoredReferenceImageDocument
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

internal sealed class StoredSegmentDocument
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public int Sequence { get; set; }

    [JsonRequired]
    public decimal StartSeconds { get; set; }

    [JsonRequired]
    public decimal EndSeconds { get; set; }

    [JsonRequired]
    public string GenerationDescription { get; set; } = string.Empty;

    [JsonRequired]
    public StoredSegmentShotSliceDocument[] ShotSlices { get; set; } = [];

    [JsonRequired]
    public string CameraStylePrompt { get; set; } = string.Empty;

    [JsonRequired]
    public Guid[] ReferenceAssetIds { get; set; } = [];
}

internal sealed class StoredSegmentShotSliceDocument
{
    [JsonRequired]
    public int ShotSequence { get; set; }

    [JsonRequired]
    public decimal StartSeconds { get; set; }

    [JsonRequired]
    public decimal EndSeconds { get; set; }
}

internal sealed class StoredProjectAgentConversationDocument
{
    [JsonRequired]
    public long NextTurnSequence { get; set; } = 1;

    [JsonRequired]
    public StoredProjectAgentTurnDocument[] Turns { get; set; } = [];
}

internal sealed class StoredProjectAgentTurnDocument
{
    [JsonRequired]
    public Guid Id { get; set; }

    [JsonRequired]
    public long Sequence { get; set; }

    // v4 turns written before this field keep an unknown, non-replayable value.
    public long ExpectedWorkspaceRevision { get; set; } = -1;

    [JsonRequired]
    public DateTimeOffset CreatedAtUtc { get; set; }

    [JsonRequired]
    public DateTimeOffset UpdatedAtUtc { get; set; }

    [JsonRequired]
    public StoredProjectAgentTargetDocument Target { get; set; } = new();

    [JsonRequired]
    public string UserInstruction { get; set; } = string.Empty;

    [JsonRequired]
    public string? AssistantSummary { get; set; }

    [JsonRequired]
    public Guid? ProposalId { get; set; }

    [JsonRequired]
    public ProjectAgentTurnState State { get; set; }

    [JsonRequired]
    public ProjectAgentContextState ContextState { get; set; }

    [JsonRequired]
    public ProjectWorkspaceErrorCode? FailureCode { get; set; }
}

internal sealed class StoredProjectAgentTargetDocument
{
    [JsonRequired]
    public ProjectAgentTargetKind Kind { get; set; }

    [JsonRequired]
    public int? ShotSequence { get; set; }

    [JsonRequired]
    public Guid? ReferenceAssetId { get; set; }

    [JsonRequired]
    public string LabelSnapshot { get; set; } = string.Empty;

    public Guid? SegmentId { get; set; }
}

internal enum LegacyProjectWorkspaceStageV5
{
    Brief = 0,
    ScriptDraft = 1,
    ReferenceAssetsDraft = 2,
    ShotDraft = 3
}

internal sealed class LegacyProjectDocumentV5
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
    public LegacyStoredWorkspaceDocumentV5 Workspace { get; set; } = new();

    [JsonRequired]
    public StoredProjectAgentConversationDocument AgentConversation { get; set; } =
        new();
}

internal sealed class LegacyStoredWorkspaceDocumentV5
{
    [JsonRequired]
    public LegacyProjectWorkspaceStageV5 Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public StoredScriptDocument? Script { get; set; }

    [JsonRequired]
    public StoredShotDocument[] Shots { get; set; } = [];

    [JsonRequired]
    public StoredReferenceAssetDocument[] ReferenceAssets { get; set; } = [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreReferenceAssetsFrozen { get; set; }

    [JsonRequired]
    public long WorkspaceRevision { get; set; }
}

internal enum LegacyProjectWorkspaceStageV4
{
    Brief = 0,
    ScriptDraft = 1,
    ShotDraft = 2,
    ReferenceAssetsReady = 3
}

internal sealed class LegacyProjectDocumentV4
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
    public LegacyStoredWorkspaceDocumentV4 Workspace { get; set; } = new();

    [JsonRequired]
    public StoredProjectAgentConversationDocument AgentConversation { get; set; } =
        new();
}

internal sealed class LegacyStoredWorkspaceDocumentV4
{
    [JsonRequired]
    public LegacyProjectWorkspaceStageV4 Stage { get; set; }

    [JsonRequired]
    public string Brief { get; set; } = string.Empty;

    [JsonRequired]
    public StoredScriptDocument? Script { get; set; }

    [JsonRequired]
    public StoredShotDocument[] Shots { get; set; } = [];

    [JsonRequired]
    public StoredReferenceAssetDocument[] ReferenceAssets { get; set; } = [];

    [JsonRequired]
    public bool IsScriptFrozen { get; set; }

    [JsonRequired]
    public bool AreShotsFrozen { get; set; }

    [JsonRequired]
    public long WorkspaceRevision { get; set; }
}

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
