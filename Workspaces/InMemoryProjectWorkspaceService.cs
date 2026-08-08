using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Agents;
using AIPromptManager.Projects;
using AIPromptManager.Projects.Storage;
using AIPromptManager.Providers;

namespace AIPromptManager.Workspaces;

public sealed partial class InMemoryProjectWorkspaceService :
    IProjectWorkspaceService,
    IProjectAgentConversationService
{
    private readonly OpenAiCompatibleProjectAgent _agent;
    private readonly ProjectJsonStore _store;
    private readonly ProjectReferenceImageStore _referenceImageStore;

    public InMemoryProjectWorkspaceService(
        OpenAiCompatibleProjectAgent agent)
        : this(agent, ProjectJsonStore.Default)
    {
    }

    public InMemoryProjectWorkspaceService(
        OpenAiCompatibleProjectAgent agent,
        PersistentProjectService projectService)
        : this(
            agent,
            projectService?.Store ??
                throw new ArgumentNullException(nameof(projectService)))
    {
    }

    internal InMemoryProjectWorkspaceService(
        OpenAiCompatibleProjectAgent agent,
        ProjectJsonStore store)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _referenceImageStore = new ProjectReferenceImageStore(store);
    }

    public Task<ProjectWorkspaceResult> GetWorkspaceAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(projectId);

        if (idError is not null)
        {
            return Task.FromResult(
                Failure(WorkspaceState.CreateEmpty(projectId), idError));
        }

        return ExecuteForProjectAsync(
            projectId,
            static (_, state, _) => Task.FromResult(Success(state)),
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> SaveDraftAsync(
        SaveProjectWorkspaceDraftCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);

        if (idError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError,
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (command.Stage != current.Stage ||
                    command.IsScriptFrozen != current.IsScriptFrozen ||
                    command.AreReferenceAssetsFrozen !=
                        current.AreReferenceAssetsFrozen)
                {
                    return Failure(
                        current,
                        InvalidStage(
                            "普通草稿保存不能改变工作台阶段或确认状态。"));
                }

                WorkspaceState candidate = current.Clone();
                string commandBrief = command.Brief ?? string.Empty;
                IReadOnlyList<ShotDraftDto> commandShots =
                    command.Shots ?? Array.Empty<ShotDraftDto>();
                IReadOnlyList<ReferenceAssetPromptDto> commandAssets =
                    command.ReferenceAssets ??
                    Array.Empty<ReferenceAssetPromptDto>();

                switch (current.Stage)
                {
                    case ProjectWorkspaceStage.Brief:
                        if (command.Script is not null ||
                            commandShots.Count != 0 ||
                            commandAssets.Count != 0)
                        {
                            return Failure(
                                current,
                                InvalidStage("初始阶段只能保存创作简报。"));
                        }

                        candidate.Brief = commandBrief;
                        break;

                    case ProjectWorkspaceStage.ScriptDraft:
                        if (!string.Equals(
                                commandBrief,
                                current.Brief,
                                StringComparison.Ordinal) ||
                            commandShots.Count != 0 ||
                            commandAssets.Count != 0)
                        {
                            return Failure(current, UpstreamFrozen("Brief"));
                        }

                        candidate.Script = command.Script;
                        break;

                    case ProjectWorkspaceStage.ReferenceAssetsDraft:
                        if (!string.Equals(
                                commandBrief,
                                current.Brief,
                                StringComparison.Ordinal) ||
                            current.Script is null ||
                            command.Script is null ||
                            !ProjectWorkspaceValidation.ScriptEquals(
                                current.Script,
                                command.Script) ||
                            commandShots.Count != 0)
                        {
                            return Failure(current, UpstreamFrozen("Script"));
                        }

                        if (!CanSaveReferenceAssetDraft(
                                current.ReferenceAssets,
                                commandAssets))
                        {
                            return Failure(
                                current,
                                Error(
                                    ProjectWorkspaceErrorCode.InvalidReferenceAssets,
                                    "参考图设定的标识、镜头关联和参考图附件不能通过普通草稿保存修改。"));
                        }

                        candidate.SetReferenceAssets(commandAssets);
                        break;

                    case ProjectWorkspaceStage.ShotDraft:
                        if (!string.Equals(
                                commandBrief,
                                current.Brief,
                                StringComparison.Ordinal) ||
                            current.Script is null ||
                            command.Script is null ||
                            !ProjectWorkspaceValidation.ScriptEquals(
                                current.Script,
                                command.Script) ||
                            !ProjectWorkspaceValidation.ReferenceAssetsEqual(
                                current.ReferenceAssets,
                                commandAssets))
                        {
                            return Failure(
                                current,
                                UpstreamFrozen("ReferenceAssets"));
                        }

                        candidate.SetShots(commandShots);
                        break;

                    default:
                        return Failure(
                            current,
                            InvalidStage("当前工作台阶段无效。"));
                }

                ProjectWorkspaceError? validationError =
                    ProjectWorkspaceValidation.ValidateWorkspace(
                        candidate.CreateSnapshot(),
                        out _);

                if (validationError is not null)
                {
                    return Failure(current, validationError);
                }

                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);
                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> GenerateScriptAsync(
        GenerateScriptCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);
        ProjectWorkspaceError? briefError =
            ProjectWorkspaceValidation.ValidateBrief(
                command.Brief,
                out string brief);

        if (idError is not null || briefError is not null ||
            command.ExpectedWorkspaceRevision < 0)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError ?? briefError ?? Error(
                    ProjectWorkspaceErrorCode.InvalidRevisionRequest,
                    "工作台版本无效。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage != ProjectWorkspaceStage.Brief ||
                    current.IsScriptFrozen)
                {
                    return Failure(
                        current,
                        InvalidStage("当前阶段不能生成新剧本。"));
                }

                if (current.WorkspaceRevision !=
                    command.ExpectedWorkspaceRevision)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.WorkspaceChanged,
                            "工作台已发生变化，请查看最新内容后重试。"));
                }

                WorkspaceState candidate = current.Clone();
                candidate.Brief = brief;

                ProjectContentAgentResult<ScriptDraftDto> agentResult =
                    await _agent.GenerateScriptAsync(
                        brief,
                        command.ModelRequest,
                        token).ConfigureAwait(false);

                if (!agentResult.IsSuccess ||
                    agentResult.Value is not ScriptDraftDto generated)
                {
                    return Failure(
                        candidate,
                        MapAgentError(
                            agentResult.Failure,
                            command.ModelRequest));
                }

                candidate.Stage = ProjectWorkspaceStage.ScriptDraft;
                candidate.Script = generated;
                candidate.Shots.Clear();
                candidate.ReferenceAssets.Clear();
                candidate.IsScriptFrozen = false;
                candidate.AreReferenceAssetsFrozen = false;

                if (ProjectWorkspaceValidation.ValidateWorkspace(
                        candidate.CreateSnapshot(),
                        out _) is not null)
                {
                    return Failure(
                        current,
                        InvalidAgentResponse(
                            "模型返回的脚本无法保存为有效工作台。"));
                }

                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);
                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> GenerateReferenceAssetsAsync(
        GenerateReferenceAssetsCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);
        ProjectWorkspaceError? scriptError =
            ProjectWorkspaceValidation.ValidateScript(
                command.CurrentScript,
                out ScriptDraftDto? currentDraft);

        if (idError is not null || scriptError is not null ||
            command.ExpectedWorkspaceRevision < 0)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError ?? scriptError ?? Error(
                    ProjectWorkspaceErrorCode.InvalidRevisionRequest,
                    "工作台版本无效。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage != ProjectWorkspaceStage.ScriptDraft ||
                    current.Script is null ||
                    current.IsScriptFrozen ||
                    current.Shots.Count != 0 ||
                    current.ReferenceAssets.Count != 0)
                {
                    return Failure(
                        current,
                        InvalidStage("当前剧本尚不能生成参考图设定。"));
                }

                if (current.WorkspaceRevision !=
                    command.ExpectedWorkspaceRevision)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.WorkspaceChanged,
                            "工作台已发生变化，请查看最新内容后重试。"));
                }

                WorkspaceState candidate = current.Clone();
                candidate.Script = currentDraft;

                ProjectContentAgentResult<IReadOnlyList<ReferenceAssetPromptDto>>
                    agentResult = await _agent.GenerateReferenceAssetsAsync(
                        current.Brief,
                        currentDraft!,
                        command.ModelRequest,
                        token).ConfigureAwait(false);

                if (!agentResult.IsSuccess ||
                    agentResult.Value is not
                        IReadOnlyList<ReferenceAssetPromptDto> generated)
                {
                    return Failure(
                        candidate,
                        MapAgentError(
                            agentResult.Failure,
                            command.ModelRequest));
                }

                if (generated.Any(value =>
                        value.ReferenceImages.Count != 0 ||
                        value.SourceShotSequences.Count != 0))
                {
                    return Failure(
                        current,
                        InvalidAgentResponse(
                            "模型生成的参考图设定不能携带镜头关联或本地附件。"));
                }

                ProjectWorkspaceError? generatedError =
                    ProjectWorkspaceValidation.ValidateReferenceAssets(
                        generated,
                        Array.Empty<ShotDraftDto>(),
                        out IReadOnlyList<ReferenceAssetPromptDto> validated);

                if (generatedError is not null)
                {
                    return Failure(
                        current,
                        InvalidAgentResponse(
                            "模型返回的参考图设定无法保存为有效工作台。"));
                }

                candidate.Stage = ProjectWorkspaceStage.ReferenceAssetsDraft;
                candidate.SetReferenceAssets(validated);
                candidate.IsScriptFrozen = true;
                candidate.Shots.Clear();
                candidate.AreReferenceAssetsFrozen = false;
                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);
                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> GenerateShotBreakdownAsync(
        GenerateShotBreakdownCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);
        ProjectWorkspaceError? scriptError =
            ProjectWorkspaceValidation.ValidateScript(
                command.CurrentScript,
                out ScriptDraftDto? currentDraft);
        ProjectWorkspaceError? assetsError =
            ProjectWorkspaceValidation.ValidateReferenceAssets(
                command.CurrentReferenceAssets,
                Array.Empty<ShotDraftDto>(),
                out IReadOnlyList<ReferenceAssetPromptDto> currentAssets);

        if (idError is not null || scriptError is not null ||
            assetsError is not null ||
            command.ExpectedWorkspaceRevision < 0)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError ?? scriptError ?? assetsError ?? Error(
                    ProjectWorkspaceErrorCode.InvalidRevisionRequest,
                    "工作台版本无效。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage !=
                        ProjectWorkspaceStage.ReferenceAssetsDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    current.AreReferenceAssetsFrozen ||
                    current.Shots.Count != 0)
                {
                    return Failure(
                        current,
                        InvalidStage("当前参考图设定尚不能生成分镜。"));
                }

                if (current.WorkspaceRevision !=
                    command.ExpectedWorkspaceRevision)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.WorkspaceChanged,
                            "工作台已发生变化，请查看最新内容后重试。"));
                }

                if (!ProjectWorkspaceValidation.ScriptEquals(
                        current.Script,
                        currentDraft!) ||
                    !CanSaveReferenceAssetDraft(
                        current.ReferenceAssets,
                        currentAssets))
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.WorkspaceChanged,
                            "用于生成分镜的剧本或参考图设定已发生变化。"));
                }

                WorkspaceState candidate = current.Clone();
                candidate.SetReferenceAssets(currentAssets);

                ProjectContentAgentResult<ShotBreakdownWithReferencesDto>
                    agentResult = await _agent.GenerateShotBreakdownAsync(
                        currentDraft!,
                        currentAssets,
                        command.ModelRequest,
                        token).ConfigureAwait(false);

                if (!agentResult.IsSuccess ||
                    agentResult.Value is not ShotBreakdownWithReferencesDto generated)
                {
                    return Failure(
                        candidate,
                        MapAgentError(
                            agentResult.Failure,
                            command.ModelRequest));
                }

                ProjectWorkspaceError? shotError =
                    ProjectWorkspaceValidation.ValidateShots(
                        generated.Shots,
                        out IReadOnlyList<ShotDraftDto> validatedShots,
                        currentDraft!.DurationSeconds);
                IReadOnlyList<ReferenceAssetPromptDto> mappedAssets =
                    MapReferenceAssetShotSequences(
                        currentAssets,
                        generated.ReferenceAssetShotSequences);
                ProjectWorkspaceError? assetError =
                    ProjectWorkspaceValidation.ValidateReferenceAssets(
                        mappedAssets,
                        validatedShots,
                        out IReadOnlyList<ReferenceAssetPromptDto>
                            validatedAssets);

                if (shotError is not null || assetError is not null)
                {
                    return Failure(
                        current,
                        InvalidAgentResponse(
                            "模型返回的分镜或参考图引用映射无法保存为有效工作台。"));
                }

                candidate.Stage = ProjectWorkspaceStage.ShotDraft;
                candidate.SetShots(validatedShots);
                candidate.SetReferenceAssets(validatedAssets);
                candidate.AreReferenceAssetsFrozen = true;
                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);
                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> ImportReferenceImagesAsync(
        ImportReferenceImagesCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);
        IReadOnlyList<string> sourcePaths =
            command.SourceFilePaths ?? Array.Empty<string>();

        if (idError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError,
                cancellationToken);
        }

        if (command.ReferenceAssetId == Guid.Empty ||
            sourcePaths.Count == 0 ||
            sourcePaths.Any(path => string.IsNullOrWhiteSpace(path)))
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.InvalidReferenceImage,
                    "请选择至少一张有效的参考图。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage is not (
                        ProjectWorkspaceStage.ReferenceAssetsDraft or
                        ProjectWorkspaceStage.ShotDraft))
                {
                    return Failure(
                        current,
                        InvalidStage("当前阶段不能添加参考图。"));
                }

                ReferenceAssetPromptDto? target =
                    current.ReferenceAssets.FirstOrDefault(
                        value => value.Id == command.ReferenceAssetId);

                if (target is null)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.ReferenceAssetNotFound,
                            "要添加参考图的设定不存在。"));
                }

                if (target.ReferenceImages.Count + sourcePaths.Count >
                    ReferenceImageRules.MaxImagesPerAsset)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.ReferenceImageLimitExceeded,
                            "每张参考图设定最多保留 8 张参考图。"));
                }

                ReferenceImageImportResult importResult =
                    await _referenceImageStore.ImportAsync(
                        command.ProjectId,
                        target.Id,
                        sourcePaths,
                        token).ConfigureAwait(false);

                if (!importResult.IsSuccess)
                {
                    return Failure(current, importResult.Error!);
                }

                WorkspaceState candidate = current.Clone();
                ReferenceAssetPromptDto candidateTarget =
                    candidate.ReferenceAssets[target.Sequence - 1];
                ReferenceImageAttachmentDto[] combined =
                    candidateTarget.ReferenceImages
                        .Concat(importResult.Images)
                        .ToArray();
                candidate.ReferenceAssets[target.Sequence - 1] =
                    CopyReferenceAsset(
                        candidateTarget,
                        Array.AsReadOnly(combined));

                if (ProjectWorkspaceValidation.ValidateWorkspace(
                        candidate.CreateSnapshot(),
                        out _) is not null)
                {
                    _referenceImageStore.DeleteReferenceImagesBestEffort(
                        command.ProjectId,
                        target.Id,
                        importResult.Images);
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.InvalidReferenceImage,
                            "导入后的参考图元数据无效。"));
                }

                try
                {
                    await PersistAsync(document, candidate, token)
                        .ConfigureAwait(false);
                }
                catch
                {
                    _referenceImageStore.DeleteReferenceImagesBestEffort(
                        command.ProjectId,
                        target.Id,
                        importResult.Images);
                    throw;
                }

                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> RemoveReferenceImageAsync(
        RemoveReferenceImageCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);

        if (idError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError,
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage is not (
                        ProjectWorkspaceStage.ReferenceAssetsDraft or
                        ProjectWorkspaceStage.ShotDraft))
                {
                    return Failure(
                        current,
                        InvalidStage("当前阶段不能移除参考图。"));
                }

                ReferenceAssetPromptDto? target =
                    current.ReferenceAssets.FirstOrDefault(
                        value => value.Id == command.ReferenceAssetId);

                if (target is null)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.ReferenceAssetNotFound,
                            "参考图设定不存在。"));
                }

                ReferenceImageAttachmentDto? image =
                    target.ReferenceImages.FirstOrDefault(
                        value => value.Id == command.ReferenceImageId);

                if (image is null)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                            "要移除的参考图不存在。"));
                }

                WorkspaceState candidate = current.Clone();
                ReferenceAssetPromptDto candidateTarget =
                    candidate.ReferenceAssets[target.Sequence - 1];
                ReferenceImageAttachmentDto[] remaining =
                    candidateTarget.ReferenceImages
                        .Where(value => value.Id != image.Id)
                        .ToArray();
                candidate.ReferenceAssets[target.Sequence - 1] =
                    CopyReferenceAsset(
                        candidateTarget,
                        Array.AsReadOnly(remaining));

                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);

                _referenceImageStore.DeleteReferenceImagesBestEffort(
                    command.ProjectId,
                    target.Id,
                    [image]);
                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> ReopenStageAsync(
        ReopenProjectWorkspaceStageCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);

        if (idError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError,
                cancellationToken);
        }

        if (!Enum.IsDefined(command.Target) ||
            !Enum.IsDefined(command.ExpectedStage))
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.InvalidReopenTarget,
                    "重新编辑目标无效。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage != command.ExpectedStage)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.WorkspaceChanged,
                            "工作台已发生变化，请查看最新内容后重试。"));
                }

                WorkspaceState candidate = current.Clone();
                bool clearsReferenceAssets = false;

                switch (command.Target)
                {
                    case ProjectWorkspaceReopenTarget.Script
                        when (current.Stage is
                            ProjectWorkspaceStage.ReferenceAssetsDraft or
                            ProjectWorkspaceStage.ShotDraft) &&
                            current.Script is not null:
                        clearsReferenceAssets = true;
                        candidate.Stage = ProjectWorkspaceStage.ScriptDraft;
                        candidate.Shots.Clear();
                        candidate.ReferenceAssets.Clear();
                        candidate.IsScriptFrozen = false;
                        candidate.AreReferenceAssetsFrozen = false;
                        break;

                    case ProjectWorkspaceReopenTarget.ReferenceAssets
                        when current.Stage == ProjectWorkspaceStage.ShotDraft &&
                            current.Script is not null &&
                            current.Shots.Count > 0:
                        candidate.Stage =
                            ProjectWorkspaceStage.ReferenceAssetsDraft;
                        candidate.Shots.Clear();
                        candidate.SetReferenceAssets(
                            candidate.ReferenceAssets.Select(value =>
                                new ReferenceAssetPromptDto(
                                    value.Id,
                                    value.Sequence,
                                    value.Kind,
                                    value.Name,
                                    value.Description,
                                    Array.Empty<int>(),
                                    value.Prompt,
                                    value.ReferenceImages)).ToArray());
                        candidate.IsScriptFrozen = true;
                        candidate.AreReferenceAssetsFrozen = false;
                        break;

                    default:
                        return Failure(
                            current,
                            Error(
                                ProjectWorkspaceErrorCode.InvalidReopenTarget,
                                "当前阶段不能重新编辑所选上游内容。"));
                }

                InvalidateConversationForReopen(
                    document,
                    command.Target,
                    DateTimeOffset.UtcNow);
                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);

                if (clearsReferenceAssets)
                {
                    _referenceImageStore.DeleteReferencesDirectoryBestEffort(
                        command.ProjectId);
                }

                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<bool> RemoveWorkspaceAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _activeProposals.TryRemove(projectId, out _);

        foreach (AgentRequestKey key in _preparations.Keys)
        {
            if (key.ProjectId == projectId)
            {
                _preparations.TryRemove(key, out _);
            }
        }

        return Task.FromResult(false);
    }

    private async Task<ProjectWorkspaceResult> ExecuteForProjectAsync(
        Guid projectId,
        Func<
            ProjectDocument,
            WorkspaceState,
            CancellationToken,
            Task<ProjectWorkspaceResult>> action,
        CancellationToken cancellationToken)
    {
        SemaphoreSlim gate = _store.GetProjectGate(projectId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        WorkspaceState? currentState = null;

        try
        {
            ProjectDocument? document =
                await _store.ReadProjectNoLockAsync(
                    projectId,
                    cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return Failure(
                    WorkspaceState.CreateEmpty(projectId),
                    Error(
                        ProjectWorkspaceErrorCode.ProjectNotFound,
                        "项目不存在或已被删除。"));
            }

            currentState = WorkspaceState.FromSnapshot(
                _store.ToWorkspace(document));

            return await action(document, currentState, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProjectStorageException exception)
        {
            return Failure(
                currentState ?? WorkspaceState.CreateEmpty(projectId),
                MapStorageError(exception));
        }
        finally
        {
            gate.Release();
        }
    }

    private Task<ProjectWorkspaceResult> FailureForProjectAsync(
        Guid projectId,
        ProjectWorkspaceError error,
        CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty)
        {
            return Task.FromResult(
                Failure(WorkspaceState.CreateEmpty(projectId), error));
        }

        return ExecuteForProjectAsync(
            projectId,
            (_, state, _) => Task.FromResult(Failure(state, error)),
            cancellationToken);
    }

    private async Task PersistAsync(
        ProjectDocument document,
        WorkspaceState state,
        CancellationToken cancellationToken)
    {
        ProjectWorkspaceDto current = _store.ToWorkspace(document);
        ProjectWorkspaceDto requested = state.CreateSnapshot();
        bool contentChanged =
            !ProjectWorkspaceValidation.WorkspaceContentEquals(
                current,
                requested);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        state.WorkspaceRevision = current.WorkspaceRevision;
        ConversationMutation conversation =
            CreateConversationMutation(document, now);

        if (contentChanged)
        {
            if (current.WorkspaceRevision == long.MaxValue)
            {
                throw new ProjectStorageException(
                    ProjectErrorCode.StorageCorrupted,
                    "工作台版本已超出可保存范围。");
            }

            state.WorkspaceRevision = checked(
                current.WorkspaceRevision + 1);
            for (int index = 0; index < conversation.Turns.Count; index++)
            {
                ProjectAgentTurnDto turn = conversation.Turns[index];

                if (turn.State is
                    ProjectAgentTurnState.Requesting or
                    ProjectAgentTurnState.ProposalReady)
                {
                    conversation.Turns[index] = ToStale(turn, now);
                }
            }

        }

        document.AgentConversation =
            ProjectJsonStore.FromAgentConversation(
                conversation.Turns,
                conversation.NextTurnSequence);
        ProjectWorkspaceDto snapshot = state.CreateSnapshot();
        ProjectWorkspaceError? validationError =
            ProjectWorkspaceValidation.ValidateWorkspace(snapshot, out _);

        if (validationError is not null)
        {
            throw new InvalidOperationException(
                "Attempted to persist an invalid project workspace.");
        }

        document.SchemaVersion = ProjectJsonStore.CurrentSchemaVersion;
        document.Workspace = ProjectJsonStore.FromWorkspace(snapshot);
        document.UpdatedAtUtc = now;

        await _store.WriteProjectNoLockAsync(document, cancellationToken)
            .ConfigureAwait(false);

        if (contentChanged)
        {
            _activeProposals.TryRemove(document.Id, out _);
        }
    }

    private static bool CanSaveReferenceAssetDraft(
        IReadOnlyList<ReferenceAssetPromptDto> current,
        IReadOnlyList<ReferenceAssetPromptDto> candidate)
    {
        if (current.Count != candidate.Count)
        {
            return false;
        }

        for (int index = 0; index < current.Count; index++)
        {
            if (!ReferenceAssetImmutableFieldsEqual(
                    current[index],
                    candidate[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<ReferenceAssetPromptDto>
        MapReferenceAssetShotSequences(
            IReadOnlyList<ReferenceAssetPromptDto> assets,
            IReadOnlyDictionary<Guid, IReadOnlyList<int>> mappings)
    {
        if (mappings.Count != assets.Count ||
            assets.Any(asset => !mappings.ContainsKey(asset.Id)))
        {
            return Array.Empty<ReferenceAssetPromptDto>();
        }

        return Array.AsReadOnly(assets.Select(asset =>
            new ReferenceAssetPromptDto(
                asset.Id,
                asset.Sequence,
                asset.Kind,
                asset.Name,
                asset.Description,
                mappings[asset.Id],
                asset.Prompt,
                asset.ReferenceImages)).ToArray());
    }

    private static bool ReferenceAssetImmutableFieldsEqual(
        ReferenceAssetPromptDto left,
        ReferenceAssetPromptDto right)
    {
        return left.Id == right.Id &&
            left.Sequence == right.Sequence &&
            IntListsEqual(
                left.SourceShotSequences,
                right.SourceShotSequences) &&
            ReferenceImagesEqual(
                left.ReferenceImages,
                right.ReferenceImages);
    }

    private static bool IntListsEqual(
        IReadOnlyList<int> left,
        IReadOnlyList<int> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static bool ReferenceImagesEqual(
        IReadOnlyList<ReferenceImageAttachmentDto> left,
        IReadOnlyList<ReferenceImageAttachmentDto> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            ReferenceImageAttachmentDto leftValue = left[index];
            ReferenceImageAttachmentDto rightValue = right[index];

            if (leftValue.Id != rightValue.Id ||
                leftValue.SizeBytes != rightValue.SizeBytes ||
                !string.Equals(
                    leftValue.FileName,
                    rightValue.FileName,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    leftValue.LocalPath,
                    rightValue.LocalPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static ReferenceAssetPromptDto CopyReferenceAsset(
        ReferenceAssetPromptDto value,
        IReadOnlyList<ReferenceImageAttachmentDto>? referenceImages = null)
    {
        ReferenceImageAttachmentDto[] imageCopies =
            (referenceImages ?? value.ReferenceImages)
                .Select(image => new ReferenceImageAttachmentDto(
                    image.Id,
                    image.FileName,
                    image.LocalPath,
                    image.SizeBytes))
                .ToArray();

        return new ReferenceAssetPromptDto(
            value.Id,
            value.Sequence,
            value.Kind,
            value.Name,
            value.Description,
            Array.AsReadOnly(value.SourceShotSequences.ToArray()),
            value.Prompt,
            Array.AsReadOnly(imageCopies));
    }

    private static ProjectWorkspaceResult Success(WorkspaceState state)
    {
        return new ProjectWorkspaceResult(
            true,
            state.CreateSnapshot(),
            null);
    }

    private static ProjectWorkspaceResult Failure(
        WorkspaceState state,
        ProjectWorkspaceError error)
    {
        return new ProjectWorkspaceResult(
            false,
            state.CreateSnapshot(),
            error);
    }

    private static ProjectWorkspaceError InvalidStage(string message)
    {
        return Error(ProjectWorkspaceErrorCode.InvalidStage, message);
    }

    private static ProjectWorkspaceError InvalidAgentResponse(string message)
    {
        return Error(ProjectWorkspaceErrorCode.InvalidAgentResponse, message);
    }

    private static ProjectWorkspaceError UpstreamFrozen(string fieldName)
    {
        return new ProjectWorkspaceError(
            ProjectWorkspaceErrorCode.UpstreamFrozen,
            fieldName,
            "上游草稿已确认，不能再修改。");
    }

    private static ProjectWorkspaceError MapStorageError(
        ProjectStorageException exception)
    {
        return exception.ErrorCode switch
        {
            ProjectErrorCode.UnsupportedStorageVersion => Error(
                ProjectWorkspaceErrorCode.UnsupportedStorageVersion,
                "项目文件版本高于当前应用支持的版本。"),
            ProjectErrorCode.StorageCorrupted => Error(
                ProjectWorkspaceErrorCode.StorageCorrupted,
                "项目主文件和备份均已损坏，无法安全加载。"),
            _ => Error(
                ProjectWorkspaceErrorCode.StorageUnavailable,
                "项目文件暂时无法读取或保存。")
        };
    }

    private static ProjectWorkspaceError MapAgentError(
        ProjectContentAgentFailure? failure,
        WorkbenchModelRequestSnapshot? modelRequest)
    {
        bool usesSelectedModel = modelRequest is not null;

        return failure switch
        {
            ProjectContentAgentFailure.ProviderNotConfigured => Error(
                ProjectWorkspaceErrorCode.ProviderNotConfigured,
                usesSelectedModel
                    ? "所选供应商不存在或已不可用。"
                    : "请先保存并选择一个默认模型供应商。"),
            ProjectContentAgentFailure.ProviderDisabled => Error(
                ProjectWorkspaceErrorCode.ProviderDisabled,
                usesSelectedModel
                    ? "所选供应商当前未启用。"
                    : "默认模型供应商当前未启用。"),
            ProjectContentAgentFailure.ModelNotConfigured => Error(
                ProjectWorkspaceErrorCode.ModelNotConfigured,
                usesSelectedModel
                    ? "所选模型不存在或已不可用。"
                    : "默认供应商没有可用的默认模型。"),
            ProjectContentAgentFailure.ReasoningOverrideUnsupported => Error(
                ProjectWorkspaceErrorCode.ReasoningOverrideUnsupported,
                "所选模型不支持按请求覆盖推理强度。"),
            ProjectContentAgentFailure.ApiKeyUnavailable => Error(
                ProjectWorkspaceErrorCode.ApiKeyUnavailable,
                usesSelectedModel
                    ? "所选供应商缺少可用的鉴权配置。"
                    : "默认供应商缺少可用的鉴权配置。"),
            ProjectContentAgentFailure.UnsupportedProviderProtocol => Error(
                ProjectWorkspaceErrorCode.UnsupportedProviderProtocol,
                "首版工作台仅支持 OpenAI-compatible 协议。"),
            ProjectContentAgentFailure.InvalidProviderEndpoint => Error(
                ProjectWorkspaceErrorCode.InvalidProviderEndpoint,
                "服务地址无效；远程地址必须使用 HTTPS，本机 loopback 可使用 HTTP。"),
            ProjectContentAgentFailure.ProviderSettingsUnavailable => Error(
                ProjectWorkspaceErrorCode.ProviderSettingsUnavailable,
                usesSelectedModel
                    ? "无法安全读取所选供应商设置。"
                    : "无法安全读取默认供应商设置。"),
            ProjectContentAgentFailure.RequestTimedOut => Error(
                ProjectWorkspaceErrorCode.RequestTimedOut,
                "模型请求已超时，请稍后重试。"),
            ProjectContentAgentFailure.RateLimited => Error(
                ProjectWorkspaceErrorCode.RateLimited,
                "模型服务当前限流，请稍后重试。"),
            ProjectContentAgentFailure.RemoteRequestFailed => Error(
                ProjectWorkspaceErrorCode.RemoteRequestFailed,
                "模型服务请求失败，未创建下游内容。"),
            _ => Error(
                ProjectWorkspaceErrorCode.InvalidAgentResponse,
                "模型返回的内容格式无效，未创建下游内容。")
        };
    }

    private static ProjectWorkspaceError Error(
        ProjectWorkspaceErrorCode code,
        string message)
    {
        return new ProjectWorkspaceError(code, null, message);
    }

    private sealed class WorkspaceState
    {
        private WorkspaceState(Guid projectId)
        {
            ProjectId = projectId;
        }

        public Guid ProjectId { get; }

        public ProjectWorkspaceStage Stage { get; set; } =
            ProjectWorkspaceStage.Brief;

        public string Brief { get; set; } = string.Empty;

        public ScriptDraftDto? Script { get; set; }

        public List<ShotDraftDto> Shots { get; } = [];

        public List<ReferenceAssetPromptDto> ReferenceAssets { get; } = [];

        public bool IsScriptFrozen { get; set; }

        public bool AreReferenceAssetsFrozen { get; set; }

        public long WorkspaceRevision { get; set; }

        public static WorkspaceState CreateEmpty(Guid projectId)
        {
            return new WorkspaceState(projectId);
        }

        public static WorkspaceState FromSnapshot(
            ProjectWorkspaceDto workspace)
        {
            WorkspaceState state = new(workspace.ProjectId)
            {
                Stage = workspace.Stage,
                Brief = workspace.Brief,
                Script = workspace.Script is null
                    ? null
                    : new ScriptDraftDto(
                        workspace.Script.Title,
                        workspace.Script.DurationSeconds,
                        workspace.Script.Content),
                IsScriptFrozen = workspace.IsScriptFrozen,
                AreReferenceAssetsFrozen =
                    workspace.AreReferenceAssetsFrozen,
                WorkspaceRevision = workspace.WorkspaceRevision
            };

            state.SetShots(workspace.Shots);
            state.SetReferenceAssets(workspace.ReferenceAssets);
            return state;
        }

        public WorkspaceState Clone()
        {
            return FromSnapshot(CreateSnapshot());
        }

        public void SetShots(IReadOnlyList<ShotDraftDto> values)
        {
            Shots.Clear();

            foreach (ShotDraftDto value in values)
            {
                Shots.Add(new ShotDraftDto(
                    value.Sequence,
                    value.TimeRange,
                    value.Description,
                    value.Prompt));
            }
        }

        public void SetReferenceAssets(
            IReadOnlyList<ReferenceAssetPromptDto> values)
        {
            ReferenceAssets.Clear();

            foreach (ReferenceAssetPromptDto value in values)
            {
                ReferenceAssets.Add(CopyReferenceAsset(value));
            }
        }

        public ProjectWorkspaceDto CreateSnapshot()
        {
            ScriptDraftDto? scriptCopy = Script is null
                ? null
                : new ScriptDraftDto(
                    Script.Title,
                    Script.DurationSeconds,
                    Script.Content);

            return new ProjectWorkspaceDto(
                ProjectId,
                Stage,
                Brief,
                scriptCopy,
                Array.AsReadOnly(Shots.ToArray()),
                Array.AsReadOnly(
                    ReferenceAssets
                        .Select(value => CopyReferenceAsset(value))
                        .ToArray()),
                IsScriptFrozen,
                AreReferenceAssetsFrozen,
                WorkspaceRevision);
        }
    }
}
