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

    public string? VisualDescription { get; set; }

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
