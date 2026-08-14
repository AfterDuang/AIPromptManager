using AIPromptManager.Workspaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Projects;

public static class ProjectRules
{
    public const int MaxNameLength = 80;
}

public sealed record ProjectSummaryDto(
    Guid Id,
    string Name);

public sealed record CreateProjectCommand(
    string? Name);

public sealed record CreateProjectFromScriptCommand(
    ScriptDraftDto? Script);

public enum ProjectStorageLocationKind
{
    InstallAdjacent,
    PackageLocalState,
    UserLocalAppData,
    Unavailable,
    Custom
}

public sealed record ProjectStorageInfo(
    string RootPath,
    ProjectStorageLocationKind LocationKind,
    bool IsAvailable,
    string? Notice);

public enum ProjectErrorCode
{
    InvalidName,
    NameTooLong,
    InvalidInitialScript,
    DuplicateName,
    NotFound,
    StorageUnavailable,
    StorageCorrupted,
    UnsupportedStorageVersion
}

public sealed record ProjectError(
    ProjectErrorCode Code);

public sealed record ProjectResult<T>(
    bool IsSuccess,
    T? Value,
    ProjectError? Error)
    where T : class;

public interface IProjectStorageInfoProvider
{
    ProjectStorageInfo StorageInfo { get; }
}

public interface IProjectService
{
    Task<IReadOnlyList<ProjectSummaryDto>> ListProjectsAsync(
        CancellationToken cancellationToken = default);

    Task<ProjectResult<ProjectSummaryDto>> CreateProjectAsync(
        CreateProjectCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectResult<ProjectSummaryDto>> CreateProjectFromScriptAsync(
        CreateProjectFromScriptCommand command,
        CancellationToken cancellationToken = default);

    Task<ProjectResult<ProjectSummaryDto>> DeleteProjectAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);
}
