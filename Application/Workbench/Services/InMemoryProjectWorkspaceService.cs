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
        ProjectWorkspaceError? maxDurationError =
            ProjectWorkspaceValidation.ValidateVideoGenerationMaxDuration(
                command.MaxVideoGenerationDurationSeconds,
                required: false,
                out int? commandMaxDuration);

        if (idError is not null || maxDurationError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError ?? maxDurationError!,
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (command.Stage != current.Stage ||
                    command.IsScriptFrozen != current.IsScriptFrozen ||
                    command.AreReferenceAssetsFrozen !=
                        current.AreReferenceAssetsFrozen ||
                    command.AreShotsFrozen != current.AreShotsFrozen)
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
                IReadOnlyList<SegmentDraftDto> commandSegments =
                    command.Segments ?? Array.Empty<SegmentDraftDto>();
                candidate.MaxVideoGenerationDurationSeconds =
                    commandMaxDuration;

                switch (current.Stage)
                {
                    case ProjectWorkspaceStage.Brief:
                        if (command.Script is not null ||
                            commandShots.Count != 0 ||
                            commandAssets.Count != 0 ||
                            commandSegments.Count != 0)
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
                            commandAssets.Count != 0 ||
                            commandSegments.Count != 0)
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
                            commandShots.Count != 0 ||
                            commandSegments.Count != 0)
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
                                commandAssets) ||
                            commandSegments.Count != 0)
                        {
                            return Failure(
                                current,
                                UpstreamFrozen("ReferenceAssets"));
                        }

                        candidate.SetShots(commandShots);
                        break;

                    case ProjectWorkspaceStage.SegmentDraft:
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
                                commandAssets) ||
                            !ProjectWorkspaceValidation.ShotsEqual(
                                current.Shots,
                                commandShots) ||
                            commandMaxDuration !=
                                current.MaxVideoGenerationDurationSeconds)
                        {
                            return Failure(current, UpstreamFrozen("Shots"));
                        }

                        if (!CanSaveSegmentDraft(
                                current.Segments,
                                commandSegments))
                        {
                            return Failure(
                                current,
                                Error(
                                    ProjectWorkspaceErrorCode.InvalidSegments,
                                    "普通草稿保存只能修改段落生成说明、画面段落和镜头风格提示词。"));
                        }

                        candidate.SetSegments(commandSegments);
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
                candidate.Segments.Clear();
                candidate.IsScriptFrozen = false;
                candidate.AreReferenceAssetsFrozen = false;
                candidate.AreShotsFrozen = false;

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
                candidate.Segments.Clear();
                candidate.AreReferenceAssetsFrozen = false;
                candidate.AreShotsFrozen = false;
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
                candidate.Segments.Clear();
                candidate.AreShotsFrozen = false;
                await PersistAsync(document, candidate, token)
                    .ConfigureAwait(false);
                return Success(candidate);
            },
            cancellationToken);
    }

    public Task<ProjectWorkspaceResult> GenerateSegmentBreakdownAsync(
        GenerateSegmentBreakdownCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);
        ProjectWorkspaceError? maxDurationError =
            ProjectWorkspaceValidation.ValidateVideoGenerationMaxDuration(
                command.MaxVideoGenerationDurationSeconds,
                required: true,
                out int? maxDuration);
        ProjectWorkspaceError? shotsError =
            ProjectWorkspaceValidation.ValidateShots(
                command.CurrentShots,
                out IReadOnlyList<ShotDraftDto> currentShots);

        if (idError is not null ||
            maxDurationError is not null ||
            shotsError is not null ||
            command.ExpectedWorkspaceRevision < 0)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError ?? maxDurationError ?? shotsError ?? Error(
                    ProjectWorkspaceErrorCode.InvalidRevisionRequest,
                    "工作台版本无效。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage != ProjectWorkspaceStage.ShotDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    !current.AreReferenceAssetsFrozen ||
                    current.AreShotsFrozen ||
                    current.Segments.Count != 0)
                {
                    return Failure(
                        current,
                        InvalidStage(
                            "当前分镜阶段不能生成视频段落。"));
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

                if (current.MaxVideoGenerationDurationSeconds !=
                        maxDuration ||
                    !ProjectWorkspaceValidation.ShotsEqual(
                        current.Shots,
                        currentShots))
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.WorkspaceChanged,
                            "用于生成段落的分镜或最大时长已发生变化。"));
                }

                IReadOnlyList<SegmentDraftDto> plan =
                    SegmentPartitioner.Partition(
                        command.ProjectId,
                        current.Shots,
                        current.ReferenceAssets,
                        maxDuration!.Value);
                ProjectContentAgentResult<
                    IReadOnlyList<SegmentContentRevisionDto>> agentResult =
                    await _agent.GenerateSegmentBreakdownAsync(
                        current.Script,
                        current.Shots,
                        current.ReferenceAssets,
                        plan,
                        command.ModelRequest,
                        token).ConfigureAwait(false);

                if (!agentResult.IsSuccess || agentResult.Value is null)
                {
                    return Failure(
                        current,
                        MapAgentError(
                            agentResult.Failure,
                            command.ModelRequest));
                }

                IReadOnlyList<SegmentDraftDto> generated =
                    MergeSegmentContent(plan, agentResult.Value);

                if (ProjectWorkspaceValidation.ValidateSegments(
                        current.ProjectId,
                        generated,
                        current.Shots,
                        current.ReferenceAssets,
                        maxDuration.Value,
                        out IReadOnlyList<SegmentDraftDto> validated)
                    is not null)
                {
                    return Failure(
                        current,
                        InvalidAgentResponse(
                            "模型返回的段落生成内容无法形成有效工作台。"));
                }

                WorkspaceState candidate = current.Clone();
                candidate.Stage = ProjectWorkspaceStage.SegmentDraft;
                candidate.SetSegments(validated);
                candidate.AreShotsFrozen = true;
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
        IReadOnlyList<IReferenceImageImportSource> sources =
            command.Sources ?? Array.Empty<IReferenceImageImportSource>();

        if (idError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError,
                cancellationToken);
        }

        if (command.ReferenceAssetId == Guid.Empty ||
            sources.Count == 0 ||
            sources.Any(source => source is null))
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.InvalidReferenceImage,
                    "请选择至少一张有效的参考图。"),
                cancellationToken);
        }

        if (sources.Count > ReferenceImageRules.MaxImportBatchItems)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.ReferenceImageLimitExceeded,
                    "单次最多导入 8 张参考图。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (document, current, token) =>
            {
                if (current.Stage is not (
                        ProjectWorkspaceStage.ReferenceAssetsDraft or
                        ProjectWorkspaceStage.ShotDraft or
                        ProjectWorkspaceStage.SegmentDraft))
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

                ReferenceImageImportResult importResult =
                    await _referenceImageStore.ImportAsync(
                        command.ProjectId,
                        target.Id,
                        target.ReferenceImages,
                        sources,
                        token).ConfigureAwait(false);

                if (!importResult.IsSuccess)
                {
                    return Failure(current, importResult.Error!);
                }

                if (importResult.Images.Count == 0)
                {
                    return Success(current, importResult.Summary);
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

                return Success(candidate, importResult.Summary);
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
                        ProjectWorkspaceStage.ShotDraft or
                        ProjectWorkspaceStage.SegmentDraft))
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

    public Task<ProjectWorkspaceResult> ExportReferenceImageAsync(
        ExportReferenceImageCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);

        if (idError is not null)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                idError,
                cancellationToken);
        }

        if (command.ReferenceAssetId == Guid.Empty)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.ReferenceAssetNotFound,
                    "要导出参考图的设定不存在。"),
                cancellationToken);
        }

        if (command.ReferenceImageId == Guid.Empty)
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "要导出的参考图不存在。"),
                cancellationToken);
        }

        if (!CanWriteToDestination(command.Destination))
        {
            return FailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.StorageUnavailable,
                    "无法写入所选的参考图导出位置。"),
                cancellationToken);
        }

        return ExecuteForProjectAsync(
            command.ProjectId,
            async (_, current, token) =>
            {
                ReferenceAssetPromptDto? target =
                    current.ReferenceAssets.FirstOrDefault(
                        value => value.Id == command.ReferenceAssetId);

                if (target is null)
                {
                    return Failure(
                        current,
                        Error(
                            ProjectWorkspaceErrorCode.ReferenceAssetNotFound,
                            "要导出参考图的设定不存在。"));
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
                            "要导出的参考图不存在。"));
                }

                ProjectWorkspaceError? exportError =
                    await CopyReferenceImageOriginalAsync(
                        image,
                        command.Destination,
                        token).ConfigureAwait(false);

                return exportError is null
                    ? Success(current)
                    : Failure(current, exportError);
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
                            ProjectWorkspaceStage.ShotDraft or
                            ProjectWorkspaceStage.SegmentDraft) &&
                            current.Script is not null:
                        clearsReferenceAssets = true;
                        candidate.Stage = ProjectWorkspaceStage.ScriptDraft;
                        candidate.Shots.Clear();
                        candidate.ReferenceAssets.Clear();
                        candidate.Segments.Clear();
                        candidate.IsScriptFrozen = false;
                        candidate.AreReferenceAssetsFrozen = false;
                        candidate.AreShotsFrozen = false;
                        break;

                    case ProjectWorkspaceReopenTarget.ReferenceAssets
                        when (current.Stage is
                            ProjectWorkspaceStage.ShotDraft or
                            ProjectWorkspaceStage.SegmentDraft) &&
                            current.Script is not null &&
                            current.Shots.Count > 0:
                        candidate.Stage =
                            ProjectWorkspaceStage.ReferenceAssetsDraft;
                        candidate.Shots.Clear();
                        candidate.Segments.Clear();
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
                        candidate.AreShotsFrozen = false;
                        break;

                    case ProjectWorkspaceReopenTarget.Shots
                        when current.Stage ==
                            ProjectWorkspaceStage.SegmentDraft &&
                            current.Script is not null &&
                            current.Shots.Count > 0:
                        candidate.Stage = ProjectWorkspaceStage.ShotDraft;
                        candidate.Segments.Clear();
                        candidate.IsScriptFrozen = true;
                        candidate.AreReferenceAssetsFrozen = true;
                        candidate.AreShotsFrozen = false;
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

    private static bool CanSaveSegmentDraft(
        IReadOnlyList<SegmentDraftDto> current,
        IReadOnlyList<SegmentDraftDto> candidate)
    {
        if (current.Count != candidate.Count)
        {
            return false;
        }

        for (int index = 0; index < current.Count; index++)
        {
            if (!ProjectWorkspaceValidation.SegmentStructureEquals(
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

    private static IReadOnlyList<SegmentDraftDto> MergeSegmentContent(
        IReadOnlyList<SegmentDraftDto> plan,
        IReadOnlyList<SegmentContentRevisionDto> content)
    {
        if (plan.Count != content.Count)
        {
            return Array.Empty<SegmentDraftDto>();
        }

        Dictionary<Guid, SegmentContentRevisionDto> byId = [];

        foreach (SegmentContentRevisionDto value in content)
        {
            if (value.Id == Guid.Empty || !byId.TryAdd(value.Id, value))
            {
                return Array.Empty<SegmentDraftDto>();
            }
        }

        SegmentDraftDto[] merged = new SegmentDraftDto[plan.Count];

        for (int index = 0; index < plan.Count; index++)
        {
            SegmentDraftDto segment = plan[index];

            if (!byId.TryGetValue(
                    segment.Id,
                    out SegmentContentRevisionDto? value) ||
                value.Sequence != segment.Sequence)
            {
                return Array.Empty<SegmentDraftDto>();
            }

            merged[index] = segment with
            {
                GenerationDescription = value.GenerationDescription,
                VisualDescription = segment.VisualDescription,
                CameraStylePrompt = value.CameraStylePrompt
            };
        }

        return Array.AsReadOnly(merged);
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

    private static SegmentDraftDto CopySegment(SegmentDraftDto value)
    {
        SegmentShotSliceDto[] slices = value.ShotSlices
            .Select(slice => new SegmentShotSliceDto(
                slice.ShotSequence,
                slice.StartSeconds,
                slice.EndSeconds))
            .ToArray();

        return new SegmentDraftDto(
            value.Id,
            value.Sequence,
            value.StartSeconds,
            value.EndSeconds,
            value.GenerationDescription,
            Array.AsReadOnly(slices),
            value.CameraStylePrompt,
            Array.AsReadOnly(value.ReferenceAssetIds.ToArray()))
        {
            VisualDescription = value.VisualDescription
        };
    }

    private static ProjectWorkspaceResult Success(WorkspaceState state)
    {
        return new ProjectWorkspaceResult(
            true,
            state.CreateSnapshot(),
            null);
    }

    private static ProjectWorkspaceResult Success(
        WorkspaceState state,
        ReferenceImageImportSummary importSummary)
    {
        return new ProjectWorkspaceResult(
            true,
            state.CreateSnapshot(),
            null,
            importSummary);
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

    private static bool CanWriteToDestination(Stream? destination)
    {
        try
        {
            return destination is not null && destination.CanWrite;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is ObjectDisposedException)
        {
            return false;
        }
    }

    private static async Task<ProjectWorkspaceError?>
        CopyReferenceImageOriginalAsync(
            ReferenceImageAttachmentDto image,
            Stream destination,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream source;

        try
        {
            source = new FileStream(
                image.LocalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception) ||
                exception is ObjectDisposedException)
        {
            return Error(
                ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                "参考图原文件缺失或无法读取。");
        }

        await using (source.ConfigureAwait(false))
        {
            try
            {
                if (source.Length != image.SizeBytes)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                        "参考图原文件缺失或已发生变化，无法导出。");
                }
            }
            catch (Exception exception)
                when (ProjectStorageRootResolver.IsStorageException(exception) ||
                    exception is ObjectDisposedException)
            {
                return Error(
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "参考图原文件缺失或无法读取。");
            }

            if (destination is FileStream destinationFile)
            {
                try
                {
                    string sourcePath = Path.GetFullPath(image.LocalPath);
                    string destinationPath = Path.GetFullPath(
                        destinationFile.Name);

                    if (string.Equals(
                            sourcePath,
                            destinationPath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return Error(
                            ProjectWorkspaceErrorCode.StorageUnavailable,
                            "导出位置不能覆盖项目中的参考图原文件。");
                    }
                }
                catch (Exception exception)
                    when (ProjectStorageRootResolver.IsStorageException(
                        exception) || exception is ObjectDisposedException)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.StorageUnavailable,
                        "无法访问所选的参考图导出位置。");
                }
            }

            try
            {
                if (destination.CanSeek)
                {
                    destination.Position = 0;
                    destination.SetLength(0);
                }
            }
            catch (Exception exception)
                when (ProjectStorageRootResolver.IsStorageException(exception) ||
                    exception is ObjectDisposedException)
            {
                return Error(
                    ProjectWorkspaceErrorCode.StorageUnavailable,
                    "无法准备所选的参考图导出位置。");
            }

            byte[] buffer = new byte[64 * 1024];
            long copiedBytes = 0;

            while (true)
            {
                int bytesRead;

                try
                {
                    bytesRead = await source.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                    when (ProjectStorageRootResolver.IsStorageException(
                        exception) || exception is ObjectDisposedException)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                        "参考图原文件在导出期间无法读取。");
                }

                if (bytesRead == 0)
                {
                    break;
                }

                try
                {
                    await destination.WriteAsync(
                        buffer.AsMemory(0, bytesRead),
                        cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                    when (ProjectStorageRootResolver.IsStorageException(
                        exception) || exception is ObjectDisposedException)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.StorageUnavailable,
                        "写入参考图导出文件失败。");
                }

                copiedBytes += bytesRead;
            }

            if (copiedBytes != image.SizeBytes)
            {
                return Error(
                    ProjectWorkspaceErrorCode.ReferenceImageNotFound,
                    "参考图原文件在导出期间发生变化，导出未完成。");
            }

            try
            {
                await destination.FlushAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
                when (ProjectStorageRootResolver.IsStorageException(exception) ||
                    exception is ObjectDisposedException)
            {
                return Error(
                    ProjectWorkspaceErrorCode.StorageUnavailable,
                    "刷新参考图导出文件失败。");
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        return null;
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

        public int? MaxVideoGenerationDurationSeconds { get; set; }

        public List<SegmentDraftDto> Segments { get; } = [];

        public bool IsScriptFrozen { get; set; }

        public bool AreReferenceAssetsFrozen { get; set; }

        public bool AreShotsFrozen { get; set; }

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
                MaxVideoGenerationDurationSeconds =
                    workspace.MaxVideoGenerationDurationSeconds,
                AreShotsFrozen = workspace.AreShotsFrozen,
                WorkspaceRevision = workspace.WorkspaceRevision
            };

            state.SetShots(workspace.Shots);
            state.SetReferenceAssets(workspace.ReferenceAssets);
            state.SetSegments(workspace.Segments);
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

        public void SetSegments(IReadOnlyList<SegmentDraftDto> values)
        {
            Segments.Clear();

            foreach (SegmentDraftDto value in values)
            {
                Segments.Add(CopySegment(value));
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
                MaxVideoGenerationDurationSeconds,
                Array.AsReadOnly(
                    Segments
                        .Select(value => CopySegment(value))
                        .ToArray()),
                IsScriptFrozen,
                AreReferenceAssetsFrozen,
                AreShotsFrozen,
                WorkspaceRevision);
        }
    }
}
