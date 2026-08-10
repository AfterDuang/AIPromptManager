using System;
using System.Collections.Generic;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Agents;

public enum ProjectAgentRequestActivity
{
    Idle,
    Requesting,
    RecentFailure
}

public sealed record ProjectAgentRequestStatus(
    long Version,
    ProjectAgentRequestActivity Activity,
    int ActiveRequestCount);

public sealed class ProjectAgentRequestStatusChangedEventArgs : EventArgs
{
    public ProjectAgentRequestStatusChangedEventArgs(
        ProjectAgentRequestStatus status)
    {
        Status = status ?? throw new ArgumentNullException(nameof(status));
    }

    public ProjectAgentRequestStatus Status { get; }
}

public interface IProjectAgentRequestStatusSource
{
    ProjectAgentRequestStatus CurrentStatus { get; }

    event EventHandler<ProjectAgentRequestStatusChangedEventArgs>?
        StatusChanged;
}

internal enum ProjectContentAgentFailure
{
    ProviderNotConfigured,
    ProviderDisabled,
    ModelNotConfigured,
    ReasoningOverrideUnsupported,
    ApiKeyUnavailable,
    UnsupportedProviderProtocol,
    InvalidProviderEndpoint,
    ProviderSettingsUnavailable,
    RequestTimedOut,
    RateLimited,
    RemoteRequestFailed,
    InvalidResponse
}

internal sealed record ProjectContentAgentResult<T>(
    bool IsSuccess,
    T? Value,
    ProjectContentAgentFailure? Failure)
    where T : class
{
    public static ProjectContentAgentResult<T> Success(T value)
    {
        return new ProjectContentAgentResult<T>(true, value, null);
    }

    public static ProjectContentAgentResult<T> Failed(
        ProjectContentAgentFailure failure)
    {
        return new ProjectContentAgentResult<T>(false, null, failure);
    }
}

internal sealed record ShotBreakdownWithReferencesDto(
    IReadOnlyList<ShotDraftDto> Shots,
    IReadOnlyDictionary<Guid, IReadOnlyList<int>>
        ReferenceAssetShotSequences);

internal sealed record SegmentContentRevisionDto(
    Guid Id,
    int Sequence,
    string GenerationDescription,
    string CameraStylePrompt);
