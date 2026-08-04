using AIPromptManager.Workspaces;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Projects;

public sealed class InMemoryProjectService : IProjectService
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private readonly object _syncRoot = new();
    private readonly List<ProjectSummaryDto> _projects = new();

    public Task<IReadOnlyList<ProjectSummaryDto>> ListProjectsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<ProjectSummaryDto> snapshot;

        lock (_syncRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            snapshot = Array.AsReadOnly(_projects.ToArray());
        }

        return Task.FromResult(snapshot);
    }

    public Task<ProjectResult<ProjectSummaryDto>> CreateProjectAsync(
        CreateProjectCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        ProjectErrorCode? validationError = NormalizeAndValidateName(
            command.Name,
            out string normalizedName);

        if (validationError is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Failure(validationError.Value));
        }

        lock (_syncRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (ProjectSummaryDto project in _projects)
            {
                if (NameComparer.Equals(project.Name, normalizedName))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Task.FromResult(Failure(ProjectErrorCode.DuplicateName));
                }
            }

            ProjectSummaryDto createdProject = new(Guid.NewGuid(), normalizedName);

            cancellationToken.ThrowIfCancellationRequested();
            _projects.Insert(0, createdProject);

            return Task.FromResult(Success(createdProject));
        }
    }

    public Task<ProjectResult<ProjectSummaryDto>> CreateProjectFromScriptAsync(
        CreateProjectFromScriptCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        ProjectWorkspaceError? validationError =
            ProjectWorkspaceValidation.ValidateScript(
                command.Script,
                out ScriptDraftDto? script);

        if (validationError is not null || script is null)
        {
            return Task.FromResult(
                Failure(ProjectErrorCode.InvalidInitialScript));
        }

        return CreateProjectAsync(
            new CreateProjectCommand(script.Title),
            cancellationToken);
    }

    public Task<ProjectResult<ProjectSummaryDto>> DeleteProjectAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_syncRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (int index = 0; index < _projects.Count; index++)
            {
                ProjectSummaryDto project = _projects[index];

                if (project.Id != projectId)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                _projects.RemoveAt(index);

                return Task.FromResult(Success(project));
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Failure(ProjectErrorCode.NotFound));
        }
    }

    private static ProjectErrorCode? NormalizeAndValidateName(
        string? name,
        out string normalizedName)
    {
        normalizedName = name?.Trim() ?? string.Empty;

        if (normalizedName.Length == 0 ||
            normalizedName.Contains('\r') ||
            normalizedName.Contains('\n'))
        {
            return ProjectErrorCode.InvalidName;
        }

        if (normalizedName.Length > ProjectRules.MaxNameLength)
        {
            return ProjectErrorCode.NameTooLong;
        }

        return null;
    }

    private static ProjectResult<ProjectSummaryDto> Success(ProjectSummaryDto project)
    {
        return new ProjectResult<ProjectSummaryDto>(
            IsSuccess: true,
            Value: project,
            Error: null);
    }

    private static ProjectResult<ProjectSummaryDto> Failure(ProjectErrorCode errorCode)
    {
        return new ProjectResult<ProjectSummaryDto>(
            IsSuccess: false,
            Value: null,
            Error: new ProjectError(errorCode));
    }
}
