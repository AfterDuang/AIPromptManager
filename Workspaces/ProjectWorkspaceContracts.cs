using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Providers;

namespace AIPromptManager.Workspaces;

public enum ProjectWorkspaceStage
{
    Brief = 0,
    ScriptDraft = 1,
    ReferenceAssetsDraft = 2,
    ShotDraft = 3
}

public enum ReferenceAssetKind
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

public enum ProjectWorkspaceReopenTarget
{
    Script = 0,
    ReferenceAssets = 1
}

public static class ReferenceImageRules
{
    public const int MaxImagesPerAsset = 8;
    public const long MaxImageBytes = 15L * 1024 * 1024;
}

public sealed record ScriptDraftDto(
    string Title,
    int DurationSeconds,
    string Content);

public sealed record ShotDraftDto(
    int Sequence,
    string TimeRange,
    string Description,
    string Prompt);

public sealed record ReferenceImageAttachmentDto(
    Guid Id,
    string FileName,
    string LocalPath,
    long SizeBytes);

public sealed record ReferenceAssetPromptDto(
    Guid Id,
    int Sequence,
    ReferenceAssetKind Kind,
    string Name,
    string Description,
    IReadOnlyList<int> SourceShotSequences,
    string Prompt,
    IReadOnlyList<ReferenceImageAttachmentDto> ReferenceImages);

public sealed record ProjectWorkspaceDto(
    Guid ProjectId,
    ProjectWorkspaceStage Stage,
    string Brief,
    ScriptDraftDto? Script,
    IReadOnlyList<ShotDraftDto> Shots,
    IReadOnlyList<ReferenceAssetPromptDto> ReferenceAssets,
    bool IsScriptFrozen,
    bool AreReferenceAssetsFrozen,
    long WorkspaceRevision);

public sealed record SaveProjectWorkspaceDraftCommand(
    Guid ProjectId,
    ProjectWorkspaceStage Stage,
    string? Brief,
    ScriptDraftDto? Script,
    IReadOnlyList<ShotDraftDto>? Shots,
    IReadOnlyList<ReferenceAssetPromptDto>? ReferenceAssets,
    bool IsScriptFrozen,
    bool AreReferenceAssetsFrozen);

public sealed record GenerateScriptCommand(
    Guid ProjectId,
    string? Brief,
    long ExpectedWorkspaceRevision,
    WorkbenchModelRequestSnapshot? ModelRequest = null);

public sealed record GenerateShotBreakdownCommand(
    Guid ProjectId,
    ScriptDraftDto? CurrentScript,
    IReadOnlyList<ReferenceAssetPromptDto>? CurrentReferenceAssets,
    long ExpectedWorkspaceRevision,
    WorkbenchModelRequestSnapshot? ModelRequest = null);

public sealed record GenerateReferenceAssetsCommand(
    Guid ProjectId,
    ScriptDraftDto? CurrentScript,
    long ExpectedWorkspaceRevision,
    WorkbenchModelRequestSnapshot? ModelRequest = null);

public sealed record ImportReferenceImagesCommand(
    Guid ProjectId,
    Guid ReferenceAssetId,
    IReadOnlyList<string>? SourceFilePaths);

public sealed record RemoveReferenceImageCommand(
    Guid ProjectId,
    Guid ReferenceAssetId,
    Guid ReferenceImageId);

public sealed record ReopenProjectWorkspaceStageCommand(
    Guid ProjectId,
    ProjectWorkspaceReopenTarget Target,
    ProjectWorkspaceStage ExpectedStage);

public enum ProjectWorkspaceErrorCode
{
    InvalidProjectId,
    ProjectNotFound,
    InvalidBrief,
    InvalidScript,
    InvalidShots,
    InvalidReferenceAssets,
    ReferenceAssetNotFound,
    InvalidReferenceImage,
    ReferenceImageNotFound,
    ReferenceImageLimitExceeded,
    InvalidRevisionRequest,
    InvalidStage,
    InvalidReopenTarget,
    WorkspaceChanged,
    UpstreamFrozen,
    ProviderNotConfigured,
    ProviderDisabled,
    ModelNotConfigured,
    ApiKeyUnavailable,
    UnsupportedProviderProtocol,
    InvalidProviderEndpoint,
    ProviderSettingsUnavailable,
    StorageUnavailable,
    StorageCorrupted,
    UnsupportedStorageVersion,
    RequestTimedOut,
    RateLimited,
    RemoteRequestFailed,
    InvalidAgentResponse,
    InvalidAgentTarget,
    InvalidAgentRequest,
    AgentRequestInProgress,
    AgentProposalPending,
    AgentProposalNotFound,
    AgentProposalExpired,
    AgentProposalAlreadyResolved,
    AgentRequestInterrupted,
    ReasoningOverrideUnsupported
}

public sealed record ProjectWorkspaceError(
    ProjectWorkspaceErrorCode Code,
    string? FieldName,
    string Message);

public sealed record ProjectWorkspaceResult(
    bool IsSuccess,
    ProjectWorkspaceDto Workspace,
    ProjectWorkspaceError? Error);

public interface IProjectWorkspaceService
{
    Task<ProjectWorkspaceResult> GetWorkspaceAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> SaveDraftAsync(
        SaveProjectWorkspaceDraftCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> GenerateScriptAsync(
        GenerateScriptCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> GenerateShotBreakdownAsync(
        GenerateShotBreakdownCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> GenerateReferenceAssetsAsync(
        GenerateReferenceAssetsCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> ImportReferenceImagesAsync(
        ImportReferenceImagesCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> RemoveReferenceImageAsync(
        RemoveReferenceImageCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> ReopenStageAsync(
        ReopenProjectWorkspaceStageCommand command,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveWorkspaceAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);
}
