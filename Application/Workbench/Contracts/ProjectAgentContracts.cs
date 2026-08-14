using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Providers;

namespace AIPromptManager.Workspaces;

public static class ProjectAgentConversationRules
{
    public const int MaxStoredTurns = 100;
    public const int MaxInstructionLength = 20_000;
    public const int MaxAssistantSummaryLength = 4_000;
    public const int MaxTargetLabelLength = 160;
    public const int MaxStoredTextLength = 500_000;

    public static readonly TimeSpan ProposalLifetime =
        TimeSpan.FromMinutes(30);
}

public enum ProjectAgentTargetKind
{
    Script = 0,
    Shot = 1,
    ReferenceAsset = 2,
    ScriptStage = 3,
    ReferenceAssetStage = 4,
    ShotStage = 5,
    Segment = 6,
    SegmentStage = 7
}

public enum ProjectAgentTurnState
{
    Requesting = 0,
    ProposalReady = 1,
    Applied = 2,
    Discarded = 3,
    Expired = 4,
    Failed = 5,
    Stale = 6
}

public enum ProjectAgentContextState
{
    Current = 0,
    UpstreamInvalidated = 1
}

public sealed record ProjectAgentTargetDto(
    ProjectAgentTargetKind Kind,
    int? ShotSequence,
    Guid? ReferenceAssetId,
    string LabelSnapshot,
    Guid? SegmentId = null);

public sealed record ProjectAgentTurnDto(
    Guid Id,
    long Sequence,
    long ExpectedWorkspaceRevision,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    ProjectAgentTargetDto Target,
    string UserInstruction,
    string? AssistantSummary,
    Guid? ProposalId,
    ProjectAgentTurnState State,
    ProjectAgentContextState ContextState,
    ProjectWorkspaceErrorCode? FailureCode);

public sealed record ProjectAgentConversationDto(
    Guid ProjectId,
    IReadOnlyList<ProjectAgentTurnDto> Turns);

public sealed record ReferenceAssetShotUsageDto(
    Guid ReferenceAssetId,
    IReadOnlyList<int> SourceShotSequences);

public sealed record ShotStageContentDto(
    IReadOnlyList<ShotDraftDto> Shots,
    IReadOnlyList<ReferenceAssetShotUsageDto> ReferenceUsages);

public sealed record SegmentStageContentDto(
    IReadOnlyList<SegmentDraftDto> Segments);

public sealed record ProjectAgentRevisionProposalDto(
    Guid ProposalId,
    Guid TurnId,
    Guid ProjectId,
    long ExpectedWorkspaceRevision,
    ProjectAgentTargetDto Target,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string Summary,
    ScriptDraftDto? ProposedScript,
    ShotDraftDto? ProposedShot,
    ReferenceAssetPromptDto? ProposedReferenceAsset,
    ShotStageContentDto? ProposedShotStage,
    IReadOnlyList<ReferenceAssetPromptDto>? ProposedReferenceAssetStage,
    SegmentDraftDto? ProposedSegment = null,
    SegmentStageContentDto? ProposedSegmentStage = null);

public sealed record PrepareProjectAgentRevisionCommand(
    Guid ProjectId,
    Guid RequestId,
    long ExpectedWorkspaceRevision,
    ProjectAgentTargetDto? Target,
    string? Instruction,
    WorkbenchModelRequestSnapshot? ModelRequest = null);

public sealed record ApplyProjectAgentRevisionProposalCommand(
    Guid ProjectId,
    Guid ProposalId,
    long ExpectedWorkspaceRevision);

public sealed record DiscardProjectAgentRevisionProposalCommand(
    Guid ProjectId,
    Guid ProposalId);

public sealed record ProjectAgentConversationResult(
    bool IsSuccess,
    ProjectAgentConversationDto Conversation,
    ProjectAgentRevisionProposalDto? ActiveProposal,
    ProjectWorkspaceError? Error);

public sealed record PrepareProjectAgentRevisionResult(
    bool IsSuccess,
    ProjectAgentConversationDto Conversation,
    ProjectAgentRevisionProposalDto? Proposal,
    ProjectWorkspaceError? Error);

public sealed record ApplyProjectAgentRevisionResult(
    bool IsSuccess,
    ProjectWorkspaceDto Workspace,
    ProjectAgentConversationDto Conversation,
    ProjectWorkspaceError? Error);

public interface IProjectAgentConversationService
{
    Task<ProjectAgentConversationResult> GetConversationAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<PrepareProjectAgentRevisionResult> PrepareRevisionAsync(
        PrepareProjectAgentRevisionCommand command,
        CancellationToken cancellationToken = default);

    Task<ApplyProjectAgentRevisionResult> ApplyRevisionAsync(
        ApplyProjectAgentRevisionProposalCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectAgentConversationResult> DiscardRevisionAsync(
        DiscardProjectAgentRevisionProposalCommand command,
        CancellationToken cancellationToken = default);
}
