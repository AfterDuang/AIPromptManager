using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Projects.Storage;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects;

public sealed class PersistentProjectService :
    IProjectService,
    IProjectStorageInfoProvider
{
    private static readonly StringComparer NameComparer =
        StringComparer.OrdinalIgnoreCase;

    private readonly ProjectJsonStore _store;

    public PersistentProjectService()
        : this(ProjectJsonStore.Default)
    {
    }

    internal PersistentProjectService(ProjectJsonStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public ProjectStorageInfo StorageInfo => _store.StorageInfo;

    internal ProjectJsonStore Store => _store;

    public async Task<IReadOnlyList<ProjectSummaryDto>> ListProjectsAsync(
        CancellationToken cancellationToken = default)
    {
        await _store.CatalogGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            IReadOnlyList<ProjectDocument> documents =
                await _store.ReadAllNoCatalogLockAsync(cancellationToken)
                    .ConfigureAwait(false);

            return documents
                .Select(document =>
                    new ProjectSummaryDto(document.Id, document.Name))
                .ToArray();
        }
        finally
        {
            _store.CatalogGate.Release();
        }
    }

    public async Task<ProjectResult<ProjectSummaryDto>> CreateProjectAsync(
        CreateProjectCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectErrorCode? validationError = NormalizeAndValidateName(
            command.Name,
            out string normalizedName);

        if (validationError is not null)
        {
            return Failure(validationError.Value);
        }

        await _store.CatalogGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            IReadOnlyList<ProjectDocument> existing =
                await _store.ReadAllNoCatalogLockAsync(cancellationToken)
                    .ConfigureAwait(false);

            if (existing.Any(project =>
                    NameComparer.Equals(project.Name, normalizedName)))
            {
                return Failure(ProjectErrorCode.DuplicateName);
            }

            Guid projectId = Guid.NewGuid();
            SemaphoreSlim gate = _store.GetProjectGate(projectId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                ProjectDocument document = ProjectJsonStore.CreateDocument(
                    projectId,
                    normalizedName,
                    now);

                await _store.WriteProjectNoLockAsync(
                    document,
                    cancellationToken).ConfigureAwait(false);

                return Success(
                    new ProjectSummaryDto(projectId, normalizedName));
            }
            finally
            {
                gate.Release();
            }
        }
        catch (ProjectStorageException exception)
        {
            return Failure(exception.ErrorCode);
        }
        finally
        {
            _store.CatalogGate.Release();
        }
    }

    public async Task<ProjectResult<ProjectSummaryDto>>
        CreateProjectFromScriptAsync(
            CreateProjectFromScriptCommand command,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? scriptError =
            ProjectWorkspaceValidation.ValidateScript(
                command.Script,
                out ScriptDraftDto? validatedScript);

        if (scriptError is not null || validatedScript is null)
        {
            return Failure(ProjectErrorCode.InvalidInitialScript);
        }

        ProjectErrorCode? nameError = NormalizeAndValidateName(
            validatedScript.Title,
            out string normalizedName);

        if (nameError is not null)
        {
            return Failure(nameError.Value);
        }

        ScriptDraftDto initialScript = new(
            normalizedName,
            validatedScript.DurationSeconds,
            validatedScript.Content);

        await _store.CatalogGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            IReadOnlyList<ProjectDocument> existing =
                await _store.ReadAllNoCatalogLockAsync(cancellationToken)
                    .ConfigureAwait(false);

            if (existing.Any(project =>
                    NameComparer.Equals(project.Name, normalizedName)))
            {
                return Failure(ProjectErrorCode.DuplicateName);
            }

            Guid projectId = Guid.NewGuid();
            SemaphoreSlim gate = _store.GetProjectGate(projectId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                ProjectDocument document =
                    ProjectJsonStore.CreateDocumentFromScript(
                        projectId,
                        normalizedName,
                        now,
                        initialScript);

                await _store.WriteProjectNoLockAsync(
                    document,
                    cancellationToken).ConfigureAwait(false);

                return Success(
                    new ProjectSummaryDto(projectId, normalizedName));
            }
            finally
            {
                gate.Release();
            }
        }
        catch (ProjectStorageException exception)
        {
            return Failure(exception.ErrorCode);
        }
        finally
        {
            _store.CatalogGate.Release();
        }
    }

    public async Task<ProjectResult<ProjectSummaryDto>> DeleteProjectAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _store.CatalogGate.WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            SemaphoreSlim gate = _store.GetProjectGate(projectId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                ProjectDocument? existing =
                    await _store.ReadProjectNoLockAsync(
                        projectId,
                        cancellationToken).ConfigureAwait(false);

                if (existing is null)
                {
                    return Failure(ProjectErrorCode.NotFound);
                }

                bool deleted =
                    await _store.DeleteProjectDirectoryNoLockAsync(
                        projectId,
                        cancellationToken).ConfigureAwait(false);

                if (!deleted)
                {
                    return Failure(ProjectErrorCode.NotFound);
                }

                return Success(
                    new ProjectSummaryDto(existing.Id, existing.Name));
            }
            finally
            {
                gate.Release();
            }
        }
        catch (ProjectStorageException exception)
        {
            return Failure(exception.ErrorCode);
        }
        finally
        {
            _store.CatalogGate.Release();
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

    private static ProjectResult<ProjectSummaryDto> Success(
        ProjectSummaryDto project)
    {
        return new ProjectResult<ProjectSummaryDto>(
            IsSuccess: true,
            Value: project,
            Error: null);
    }

    private static ProjectResult<ProjectSummaryDto> Failure(
        ProjectErrorCode errorCode)
    {
        return new ProjectResult<ProjectSummaryDto>(
            IsSuccess: false,
            Value: null,
            Error: new ProjectError(errorCode));
    }
}
