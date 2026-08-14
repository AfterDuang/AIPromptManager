using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Providers;

namespace AIPromptManager.Workspaces;

public enum ProjectWorkspaceStage
{
    Brief = 0,
    ScriptDraft = 1,
    ReferenceAssetsDraft = 2,
    ShotDraft = 3,
    SegmentDraft = 4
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
    ReferenceAssets = 1,
    Shots = 2
}

public static class VideoGenerationRules
{
    public const int MinDurationSeconds = 1;
    public const int MaxDurationSeconds = 600;
}

public static class ReferenceImageRules
{
    public const int MaxImagesPerAsset = 8;
    public const int MaxImportBatchItems = 8;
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

public sealed record SegmentShotSliceDto(
    int ShotSequence,
    decimal StartSeconds,
    decimal EndSeconds);

public sealed record SegmentDraftDto(
    Guid Id,
    int Sequence,
    decimal StartSeconds,
    decimal EndSeconds,
    string GenerationDescription,
    IReadOnlyList<SegmentShotSliceDto> ShotSlices,
    string CameraStylePrompt,
    IReadOnlyList<Guid> ReferenceAssetIds)
{
    public string VisualDescription { get; init; } = string.Empty;

    public decimal DurationSeconds => EndSeconds - StartSeconds;
}

public sealed record ProjectWorkspaceDto(
    Guid ProjectId,
    ProjectWorkspaceStage Stage,
    string Brief,
    ScriptDraftDto? Script,
    IReadOnlyList<ShotDraftDto> Shots,
    IReadOnlyList<ReferenceAssetPromptDto> ReferenceAssets,
    int? MaxVideoGenerationDurationSeconds,
    IReadOnlyList<SegmentDraftDto> Segments,
    bool IsScriptFrozen,
    bool AreReferenceAssetsFrozen,
    bool AreShotsFrozen,
    long WorkspaceRevision);

public sealed record SaveProjectWorkspaceDraftCommand(
    Guid ProjectId,
    ProjectWorkspaceStage Stage,
    string? Brief,
    ScriptDraftDto? Script,
    IReadOnlyList<ShotDraftDto>? Shots,
    IReadOnlyList<ReferenceAssetPromptDto>? ReferenceAssets,
    int? MaxVideoGenerationDurationSeconds,
    IReadOnlyList<SegmentDraftDto>? Segments,
    bool IsScriptFrozen,
    bool AreReferenceAssetsFrozen,
    bool AreShotsFrozen);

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

public sealed record GenerateSegmentBreakdownCommand(
    Guid ProjectId,
    IReadOnlyList<ShotDraftDto> CurrentShots,
    int MaxVideoGenerationDurationSeconds,
    long ExpectedWorkspaceRevision,
    WorkbenchModelRequestSnapshot? ModelRequest = null);

/// <summary>
/// 可重复打开的参考图导入源。调用方负责保证每次调用都返回位于起始位置的独立可读流；
/// 工作区服务负责释放返回的流。
/// </summary>
public interface IReferenceImageImportSource
{
    string FileName { get; }

    ValueTask<Stream> OpenReadAsync(
        CancellationToken cancellationToken = default);
}

public sealed record ImportReferenceImagesCommand(
    Guid ProjectId,
    Guid ReferenceAssetId,
    IReadOnlyList<IReferenceImageImportSource>? Sources);

public sealed record ReferenceImageImportSummary(
    int SourceCount,
    int ImportedCount,
    int DuplicateCount);

public sealed record RemoveReferenceImageCommand(
    Guid ProjectId,
    Guid ReferenceAssetId,
    Guid ReferenceImageId);

/// <param name="Destination">
/// 调用方持有并负责释放的可写流。可定位流会先归零并截断；不可定位流从当前位置写入。
/// </param>
public sealed record ExportReferenceImageCommand(
    Guid ProjectId,
    Guid ReferenceAssetId,
    Guid ReferenceImageId,
    Stream Destination);

public sealed record PrepareReferenceImageDragExportCommand(
    Guid ProjectId,
    Guid ReferenceAssetId,
    Guid ReferenceImageId);

/// <summary>
/// 拖出专用的独立临时副本租约。<see cref="FilePath"/> 始终位于应用拥有的临时目录，
/// 绝不指向项目附件。
/// </summary>
public sealed record ReferenceImageDragExportLease(
    Guid LeaseId,
    string FilePath,
    string FileName);

public sealed record ReferenceImageDragExportResult(
    bool IsSuccess,
    ReferenceImageDragExportLease? Lease,
    ProjectWorkspaceError? Error);

public enum ReferenceImageDragExportCompletionOutcome
{
    Completed = 0,
    Cancelled = 1,
    Failed = 2
}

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
    ReasoningOverrideUnsupported,
    InvalidVideoGenerationMaxDuration,
    InvalidSegments,
    SegmentNotFound
}

public sealed record ProjectWorkspaceError(
    ProjectWorkspaceErrorCode Code,
    string? FieldName,
    string Message);

public sealed record ProjectWorkspaceResult(
    bool IsSuccess,
    ProjectWorkspaceDto Workspace,
    ProjectWorkspaceError? Error,
    ReferenceImageImportSummary? ImportSummary = null);

public interface IReferenceImageDragExportService
{
    Task<ReferenceImageDragExportResult> PrepareAsync(
        PrepareReferenceImageDragExportCommand command,
        CancellationToken cancellationToken = default);

    Task CompleteAsync(
        Guid leaseId,
        ReferenceImageDragExportCompletionOutcome outcome,
        CancellationToken cancellationToken = default);

    Task SweepExpiredAsync(
        CancellationToken cancellationToken = default);
}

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

    Task<ProjectWorkspaceResult> GenerateSegmentBreakdownAsync(
        GenerateSegmentBreakdownCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> ImportReferenceImagesAsync(
        ImportReferenceImagesCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> RemoveReferenceImageAsync(
        RemoveReferenceImageCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> ExportReferenceImageAsync(
        ExportReferenceImageCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectWorkspaceResult> ReopenStageAsync(
        ReopenProjectWorkspaceStageCommand command,
        CancellationToken cancellationToken = default);

    Task<bool> RemoveWorkspaceAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);
}
