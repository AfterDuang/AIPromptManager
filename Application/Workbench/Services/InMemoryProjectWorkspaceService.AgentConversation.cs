using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Agents;
using AIPromptManager.Projects;
using AIPromptManager.Projects.Storage;
using AIPromptManager.Providers;

namespace AIPromptManager.Workspaces;

public sealed partial class InMemoryProjectWorkspaceService
{
    private readonly ConcurrentDictionary<Guid, ActiveRevisionProposal>
        _activeProposals = new();

    private readonly ConcurrentDictionary<
        AgentRequestKey,
        AgentPreparationEntry>
        _preparations = new();

    public async Task<ProjectAgentConversationResult> GetConversationAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(projectId);

        if (idError is not null)
        {
            return ConversationFailure(projectId, idError);
        }

        SemaphoreSlim gate = _store.GetProjectGate(projectId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                projectId,
                cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return ConversationFailure(
                    projectId,
                    Error(
                        ProjectWorkspaceErrorCode.ProjectNotFound,
                        "项目不存在或已被删除。"));
            }

            ConversationView view = CreateConversationView(
                document,
                DateTimeOffset.UtcNow);

            return new ProjectAgentConversationResult(
                true,
                view.Conversation,
                view.ActiveProposal?.Proposal,
                null);
        }
        catch (ProjectStorageException exception)
        {
            return ConversationFailure(projectId, MapStorageError(exception));
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<PrepareProjectAgentRevisionResult> PrepareRevisionAsync(
        PrepareProjectAgentRevisionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.ProjectId == Guid.Empty || command.RequestId == Guid.Empty)
        {
            return PrepareRevisionCoreAsync(command, cancellationToken);
        }

        AgentRequestKey key = new(command.ProjectId, command.RequestId);
        AgentPreparationFingerprint fingerprint = new(
            command.Target,
            command.Instruction,
            command.ExpectedWorkspaceRevision,
            command.ModelRequest);
        AgentPreparationEntry candidate = new(
            fingerprint,
            new Lazy<Task<PrepareProjectAgentRevisionResult>>(
                () => PrepareRevisionCoreAsync(
                    command,
                    CancellationToken.None),
                LazyThreadSafetyMode.ExecutionAndPublication));
        AgentPreparationEntry selected =
            _preparations.GetOrAdd(key, candidate);

        if (selected.Fingerprint != fingerprint)
        {
            return PrepareFailureForProjectAsync(
                command.ProjectId,
                Error(
                    ProjectWorkspaceErrorCode.InvalidAgentRequest,
                    "同一 Agent 请求标识不能用于不同内容。"),
                cancellationToken);
        }

        Task<PrepareProjectAgentRevisionResult> preparation =
            selected.Preparation.Value;
        EnsurePreparationCleanup(key, selected, preparation);
        return AwaitPreparationAsync(preparation, cancellationToken);
    }

    private static async Task<PrepareProjectAgentRevisionResult>
        AwaitPreparationAsync(
            Task<PrepareProjectAgentRevisionResult> preparation,
            CancellationToken cancellationToken)
    {
        return await preparation.WaitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private void EnsurePreparationCleanup(
        AgentRequestKey key,
        AgentPreparationEntry entry,
        Task<PrepareProjectAgentRevisionResult> preparation)
    {
        if (Interlocked.CompareExchange(
                ref entry.CleanupStarted,
                1,
                0) != 0)
        {
            return;
        }

        _ = CleanupPreparationAsync(key, entry, preparation);
    }

    private async Task CleanupPreparationAsync(
        AgentRequestKey key,
        AgentPreparationEntry entry,
        Task<PrepareProjectAgentRevisionResult> preparation)
    {
        try
        {
            await preparation.ConfigureAwait(false);
        }
        catch
        {
            // The shared task fault is observed only for cleanup.
        }
        finally
        {
            ICollection<KeyValuePair<AgentRequestKey, AgentPreparationEntry>>
                entries = _preparations;
            entries.Remove(new KeyValuePair<
                AgentRequestKey,
                AgentPreparationEntry>(key, entry));
        }
    }

    private async Task<PrepareProjectAgentRevisionResult>
        PrepareRevisionCoreAsync(
            PrepareProjectAgentRevisionCommand command,
            CancellationToken cancellationToken)
    {
        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);
        ProjectWorkspaceError? targetError =
            ProjectWorkspaceValidation.ValidateAgentTarget(
                command.Target,
                out ProjectAgentTargetDto? suppliedTarget);
        ProjectWorkspaceError? instructionError =
            ProjectWorkspaceValidation.ValidateAgentInstruction(
                command.Instruction,
                out string instruction);

        ProjectWorkspaceError? commandError = idError ??
            (command.RequestId == Guid.Empty ||
             command.ExpectedWorkspaceRevision < 0
                ? Error(
                    ProjectWorkspaceErrorCode.InvalidAgentRequest,
                    "Agent 请求标识或工作台版本无效。")
                : null) ??
            targetError ?? instructionError;

        if (commandError is not null)
        {
            return await PrepareFailureForProjectAsync(
                command.ProjectId,
                commandError,
                cancellationToken).ConfigureAwait(false);
        }

        PreparedRevisionRequest? prepared = null;
        SemaphoreSlim gate = _store.GetProjectGate(command.ProjectId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                command.ProjectId,
                cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return PrepareFailure(
                    command.ProjectId,
                    Error(
                        ProjectWorkspaceErrorCode.ProjectNotFound,
                        "项目不存在或已被删除。"));
            }

            WorkspaceState current = WorkspaceState.FromSnapshot(
                _store.ToWorkspace(document));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ConversationMutation conversation =
                CreateConversationMutation(document, now);
            ProjectAgentTurnDto? existing = conversation.Turns
                .FirstOrDefault(value => value.Id == command.RequestId);

            if (existing is not null)
            {
                return PrepareExistingResult(
                    document,
                    existing,
                    suppliedTarget!,
                    instruction,
                    command.ExpectedWorkspaceRevision,
                    now);
            }

            ProjectAgentTurnDto? active = conversation.Turns
                .FirstOrDefault(value => value.State is
                    ProjectAgentTurnState.Requesting or
                    ProjectAgentTurnState.ProposalReady);

            if (active is not null)
            {
                ProjectWorkspaceError activeError = active.State ==
                    ProjectAgentTurnState.Requesting
                        ? Error(
                            ProjectWorkspaceErrorCode.AgentRequestInProgress,
                            "当前项目已有 Agent 请求正在处理。")
                        : Error(
                            ProjectWorkspaceErrorCode.AgentProposalPending,
                            "请先应用或放弃当前 Agent 修订提案。");
                return PrepareFailure(
                    document,
                    conversation,
                    activeError);
            }

            if (current.WorkspaceRevision !=
                command.ExpectedWorkspaceRevision)
            {
                return PrepareFailure(
                    document,
                    conversation,
                    Error(
                        ProjectWorkspaceErrorCode.WorkspaceChanged,
                        "工作台已发生变化，请查看最新内容后重试。"));
            }

            ProjectWorkspaceError? resolutionError =
                ResolvePreparedRevision(
                    current,
                    suppliedTarget!,
                    instruction,
                    command.ModelRequest,
                    out prepared);

            if (resolutionError is not null)
            {
                return PrepareFailure(
                    document,
                    conversation,
                    resolutionError);
            }

            if (document.AgentConversation.NextTurnSequence == long.MaxValue)
            {
                return PrepareFailure(
                    document,
                    conversation,
                    Error(
                        ProjectWorkspaceErrorCode.StorageCorrupted,
                        "Agent 对话序号已超出可保存范围。"));
            }

            long sequence = document.AgentConversation.NextTurnSequence;
            ProjectAgentTurnDto requestingTurn = new(
                command.RequestId,
                sequence,
                command.ExpectedWorkspaceRevision,
                now,
                now,
                prepared!.Target,
                instruction,
                null,
                null,
                ProjectAgentTurnState.Requesting,
                ProjectAgentContextState.Current,
                null);
            conversation.Turns.Add(requestingTurn);
            conversation.NextTurnSequence = checked(sequence + 1);
            PruneConversation(conversation.Turns);
            document.AgentConversation =
                ProjectJsonStore.FromAgentConversation(
                    conversation.Turns,
                    conversation.NextTurnSequence);
            await WriteDocumentNoLockAsync(document, now, cancellationToken)
                .ConfigureAwait(false);
            prepared = prepared with
            {
                RequestId = command.RequestId,
                ExpectedWorkspaceRevision =
                    command.ExpectedWorkspaceRevision
            };
        }
        catch (ProjectStorageException exception)
        {
            return PrepareFailure(
                command.ProjectId,
                MapStorageError(exception));
        }
        finally
        {
            gate.Release();
        }

        GeneratedRevision generated;

        try
        {
            generated = await GenerateRevisionAsync(
                prepared!,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            await MarkRequestInterruptedBestEffortAsync(
                command.ProjectId,
                command.RequestId).ConfigureAwait(false);
            throw;
        }

        try
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            await MarkRequestInterruptedBestEffortAsync(
                command.ProjectId,
                command.RequestId).ConfigureAwait(false);
            throw;
        }

        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                command.ProjectId,
                cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return PrepareFailure(
                    command.ProjectId,
                    Error(
                        ProjectWorkspaceErrorCode.ProjectNotFound,
                        "项目不存在或已被删除。"));
            }

            WorkspaceState current = WorkspaceState.FromSnapshot(
                _store.ToWorkspace(document));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ConversationMutation conversation =
                CreateConversationMutation(document, now);
            int turnIndex = conversation.Turns.FindIndex(
                value => value.Id == command.RequestId);

            if (turnIndex < 0 ||
                conversation.Turns[turnIndex].State !=
                    ProjectAgentTurnState.Requesting)
            {
                return PrepareFailure(
                    document,
                    conversation,
                    Error(
                        ProjectWorkspaceErrorCode.WorkspaceChanged,
                        "Agent 请求期间工作台已发生变化。"));
            }

            if (current.WorkspaceRevision !=
                prepared!.ExpectedWorkspaceRevision)
            {
                conversation.Turns[turnIndex] =
                    ToStale(conversation.Turns[turnIndex], now);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                return PrepareFailure(
                    document,
                    conversation,
                    Error(
                        ProjectWorkspaceErrorCode.WorkspaceChanged,
                        "Agent 请求期间工作台已发生变化。"));
            }

            if (generated.Error is ProjectWorkspaceError generationError)
            {
                conversation.Turns[turnIndex] =
                    ToFailed(
                        conversation.Turns[turnIndex],
                        now,
                        generationError.Code);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                return PrepareFailure(
                    document,
                    conversation,
                    generationError);
            }

            Guid proposalId = Guid.NewGuid();
            DateTimeOffset expiresAt = now +
                ProjectAgentConversationRules.ProposalLifetime;
            ProjectAgentRevisionProposalDto proposal =
                generated.CreateProposal(
                    proposalId,
                    command.RequestId,
                    command.ProjectId,
                    prepared.ExpectedWorkspaceRevision,
                    prepared.Target,
                    now,
                    expiresAt);
            conversation.Turns[turnIndex] =
                conversation.Turns[turnIndex] with
                {
                    UpdatedAtUtc = now,
                    AssistantSummary = generated.Summary,
                    ProposalId = proposalId,
                    State = ProjectAgentTurnState.ProposalReady,
                    FailureCode = null
                };
            document.AgentConversation =
                ProjectJsonStore.FromAgentConversation(
                    conversation.Turns,
                    conversation.NextTurnSequence);
            await WriteDocumentNoLockAsync(document, now, cancellationToken)
                .ConfigureAwait(false);

            ActiveRevisionProposal activeProposal = new(
                proposal,
                generated);
            _activeProposals[command.ProjectId] = activeProposal;

            return new PrepareProjectAgentRevisionResult(
                true,
                new ProjectAgentConversationDto(
                    command.ProjectId,
                    Array.AsReadOnly(conversation.Turns.ToArray())),
                proposal,
                null);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            await MarkRequestInterruptedNoLockBestEffortAsync(
                command.ProjectId,
                command.RequestId).ConfigureAwait(false);
            throw;
        }
        catch (ProjectStorageException exception)
        {
            return PrepareFailure(
                command.ProjectId,
                MapStorageError(exception));
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ApplyProjectAgentRevisionResult> ApplyRevisionAsync(
        ApplyProjectAgentRevisionProposalCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);

        if (idError is not null ||
            command.ProposalId == Guid.Empty ||
            command.ExpectedWorkspaceRevision < 0)
        {
            return await ApplyFailureForProjectAsync(
                command.ProjectId,
                idError ?? Error(
                    ProjectWorkspaceErrorCode.InvalidAgentRequest,
                    "Agent 提案标识或工作台版本无效。"),
                cancellationToken).ConfigureAwait(false);
        }

        SemaphoreSlim gate = _store.GetProjectGate(command.ProjectId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                command.ProjectId,
                cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return ApplyFailure(
                    WorkspaceState.CreateEmpty(command.ProjectId),
                    EmptyConversation(command.ProjectId),
                    Error(
                        ProjectWorkspaceErrorCode.ProjectNotFound,
                        "项目不存在或已被删除。"));
            }

            WorkspaceState current = WorkspaceState.FromSnapshot(
                _store.ToWorkspace(document));
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ConversationMutation conversation =
                CreateConversationMutation(document, now);
            int turnIndex = conversation.Turns.FindIndex(
                value => value.ProposalId == command.ProposalId);

            if (turnIndex < 0)
            {
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.AgentProposalNotFound,
                        "Agent 修订提案不存在。"));
            }

            ProjectAgentTurnDto turn = conversation.Turns[turnIndex];

            if (turn.State != ProjectAgentTurnState.ProposalReady)
            {
                ProjectWorkspaceError resolvedError = turn.State ==
                    ProjectAgentTurnState.Expired
                        ? Error(
                            ProjectWorkspaceErrorCode.AgentProposalExpired,
                            "Agent 修订提案已过期。")
                        : Error(
                            ProjectWorkspaceErrorCode.AgentProposalAlreadyResolved,
                            "Agent 修订提案已经处理。 ");
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    resolvedError);
            }

            if (!_activeProposals.TryGetValue(
                    command.ProjectId,
                    out ActiveRevisionProposal? active) ||
                active.Proposal.ProposalId != command.ProposalId)
            {
                conversation.Turns[turnIndex] = ToExpired(turn, now);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.AgentProposalExpired,
                        "Agent 修订提案已过期。"));
            }

            if (now >= active.Proposal.ExpiresAtUtc)
            {
                conversation.Turns[turnIndex] = ToExpired(turn, now);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                _activeProposals.TryRemove(command.ProjectId, out _);
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.AgentProposalExpired,
                        "Agent 修订提案已过期。"));
            }

            if (command.ExpectedWorkspaceRevision !=
                    current.WorkspaceRevision ||
                active.Proposal.ExpectedWorkspaceRevision !=
                    current.WorkspaceRevision ||
                command.ExpectedWorkspaceRevision !=
                    active.Proposal.ExpectedWorkspaceRevision)
            {
                conversation.Turns[turnIndex] = ToStale(turn, now);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                _activeProposals.TryRemove(command.ProjectId, out _);
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.WorkspaceChanged,
                        "工作台已发生变化，不能应用旧提案。"));
            }

            ProjectWorkspaceError? applyError = ApplyGeneratedRevision(
                current,
                active.Generated,
                out WorkspaceState? candidate);

            if (applyError is not null || candidate is null)
            {
                conversation.Turns[turnIndex] = ToStale(turn, now);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                _activeProposals.TryRemove(command.ProjectId, out _);
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    applyError ?? Error(
                        ProjectWorkspaceErrorCode.InvalidAgentResponse,
                        "Agent 修订提案无法应用。"));
            }

            candidate.WorkspaceRevision = checked(
                current.WorkspaceRevision + 1);
            ProjectWorkspaceDto workspace = candidate.CreateSnapshot();
            HashSet<Guid> retainedAssetIds = workspace.ReferenceAssets
                .Select(value => value.Id)
                .ToHashSet();
            ReferenceAssetPromptDto[] removedAssets = current.ReferenceAssets
                .Where(value => !retainedAssetIds.Contains(value.Id))
                .ToArray();

            if (ProjectWorkspaceValidation.ValidateWorkspace(
                    workspace,
                    out _) is not null)
            {
                return ApplyFailure(
                    current,
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.InvalidAgentResponse,
                        "Agent 修订提案无法形成有效工作台。"));
            }

            conversation.Turns[turnIndex] = turn with
            {
                UpdatedAtUtc = now,
                State = ProjectAgentTurnState.Applied,
                FailureCode = null
            };
            document.SchemaVersion = ProjectJsonStore.CurrentSchemaVersion;
            document.Workspace = ProjectJsonStore.FromWorkspace(workspace);
            document.AgentConversation =
                ProjectJsonStore.FromAgentConversation(
                    conversation.Turns,
                    conversation.NextTurnSequence);
            document.UpdatedAtUtc = now;
            await _store.WriteProjectNoLockAsync(document, cancellationToken)
                .ConfigureAwait(false);
            _activeProposals.TryRemove(command.ProjectId, out _);

            foreach (ReferenceAssetPromptDto removedAsset in removedAssets)
            {
                _referenceImageStore.DeleteReferenceImagesBestEffort(
                    command.ProjectId,
                    removedAsset.Id,
                    removedAsset.ReferenceImages);
            }

            return new ApplyProjectAgentRevisionResult(
                true,
                workspace,
                ToConversation(document.Id, conversation.Turns),
                null);
        }
        catch (ProjectStorageException exception)
        {
            return ApplyFailure(
                WorkspaceState.CreateEmpty(command.ProjectId),
                EmptyConversation(command.ProjectId),
                MapStorageError(exception));
        }
        catch (OverflowException)
        {
            return ApplyFailure(
                WorkspaceState.CreateEmpty(command.ProjectId),
                EmptyConversation(command.ProjectId),
                Error(
                    ProjectWorkspaceErrorCode.StorageCorrupted,
                    "工作台版本已超出可保存范围。"));
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ProjectAgentConversationResult> DiscardRevisionAsync(
        DiscardProjectAgentRevisionProposalCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ProjectWorkspaceError? idError =
            ProjectWorkspaceValidation.ValidateProjectId(command.ProjectId);

        if (idError is not null || command.ProposalId == Guid.Empty)
        {
            return await ConversationFailureForProjectAsync(
                command.ProjectId,
                idError ?? Error(
                    ProjectWorkspaceErrorCode.InvalidAgentRequest,
                    "Agent 提案标识无效。"),
                cancellationToken).ConfigureAwait(false);
        }

        SemaphoreSlim gate = _store.GetProjectGate(command.ProjectId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                command.ProjectId,
                cancellationToken).ConfigureAwait(false);

            if (document is null)
            {
                return ConversationFailure(
                    command.ProjectId,
                    Error(
                        ProjectWorkspaceErrorCode.ProjectNotFound,
                        "项目不存在或已被删除。"));
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            ConversationMutation conversation =
                CreateConversationMutation(document, now);
            int turnIndex = conversation.Turns.FindIndex(
                value => value.ProposalId == command.ProposalId);

            if (turnIndex < 0)
            {
                return ConversationFailure(
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.AgentProposalNotFound,
                        "Agent 修订提案不存在。"));
            }

            ProjectAgentTurnDto turn = conversation.Turns[turnIndex];

            if (turn.State != ProjectAgentTurnState.ProposalReady)
            {
                ProjectWorkspaceError resolvedError = turn.State ==
                    ProjectAgentTurnState.Expired
                        ? Error(
                            ProjectWorkspaceErrorCode.AgentProposalExpired,
                            "Agent 修订提案已过期。")
                        : Error(
                            ProjectWorkspaceErrorCode.AgentProposalAlreadyResolved,
                            "Agent 修订提案已经处理。 ");
                return ConversationFailure(
                    ToConversation(document.Id, conversation.Turns),
                    resolvedError);
            }

            if (!_activeProposals.TryGetValue(
                    command.ProjectId,
                    out ActiveRevisionProposal? active) ||
                active.Proposal.ProposalId != command.ProposalId ||
                now >= active.Proposal.ExpiresAtUtc)
            {
                conversation.Turns[turnIndex] = ToExpired(turn, now);
                document.AgentConversation =
                    ProjectJsonStore.FromAgentConversation(
                        conversation.Turns,
                        conversation.NextTurnSequence);
                await WriteDocumentNoLockAsync(
                    document,
                    now,
                    cancellationToken).ConfigureAwait(false);
                _activeProposals.TryRemove(command.ProjectId, out _);
                return ConversationFailure(
                    ToConversation(document.Id, conversation.Turns),
                    Error(
                        ProjectWorkspaceErrorCode.AgentProposalExpired,
                        "Agent 修订提案已过期。"));
            }

            conversation.Turns[turnIndex] = turn with
            {
                UpdatedAtUtc = now,
                State = ProjectAgentTurnState.Discarded,
                FailureCode = null
            };
            document.AgentConversation =
                ProjectJsonStore.FromAgentConversation(
                    conversation.Turns,
                    conversation.NextTurnSequence);
            await WriteDocumentNoLockAsync(document, now, cancellationToken)
                .ConfigureAwait(false);
            _activeProposals.TryRemove(command.ProjectId, out _);

            return new ProjectAgentConversationResult(
                true,
                ToConversation(document.Id, conversation.Turns),
                null,
                null);
        }
        catch (ProjectStorageException exception)
        {
            return ConversationFailure(
                command.ProjectId,
                MapStorageError(exception));
        }
        finally
        {
            gate.Release();
        }
    }

    private ConversationView CreateConversationView(
        ProjectDocument document,
        DateTimeOffset now)
    {
        ProjectAgentConversationDto stored =
            ProjectJsonStore.ToAgentConversation(document);
        ProjectAgentTurnDto[] turns = new ProjectAgentTurnDto[
            stored.Turns.Count];
        ActiveRevisionProposal? activeProposal = null;

        for (int index = 0; index < stored.Turns.Count; index++)
        {
            turns[index] = NormalizeTransientTurn(
                document.Id,
                stored.Turns[index],
                document.Workspace.WorkspaceRevision,
                now,
                out ActiveRevisionProposal? turnProposal);

            if (turnProposal is not null)
            {
                activeProposal = turnProposal;
            }
        }

        return new ConversationView(
            new ProjectAgentConversationDto(
                document.Id,
                Array.AsReadOnly(turns)),
            activeProposal);
    }

    private ConversationMutation CreateConversationMutation(
        ProjectDocument document,
        DateTimeOffset now)
    {
        ProjectAgentConversationDto stored =
            ProjectJsonStore.ToAgentConversation(document);
        List<ProjectAgentTurnDto> turns = new(stored.Turns.Count);

        foreach (ProjectAgentTurnDto turn in stored.Turns)
        {
            turns.Add(NormalizeTransientTurn(
                document.Id,
                turn,
                document.Workspace.WorkspaceRevision,
                now,
                out _));
        }

        return new ConversationMutation(
            turns,
            document.AgentConversation.NextTurnSequence);
    }

    private ProjectAgentTurnDto NormalizeTransientTurn(
        Guid projectId,
        ProjectAgentTurnDto turn,
        long workspaceRevision,
        DateTimeOffset now,
        out ActiveRevisionProposal? activeProposal)
    {
        activeProposal = null;

        if (turn.State == ProjectAgentTurnState.Requesting)
        {
            AgentRequestKey key = new(projectId, turn.Id);
            return _preparations.ContainsKey(key)
                ? turn
                : ToFailed(
                    turn,
                    now,
                    ProjectWorkspaceErrorCode.AgentRequestInterrupted);
        }

        if (turn.State != ProjectAgentTurnState.ProposalReady)
        {
            return turn;
        }

        if (!_activeProposals.TryGetValue(
                projectId,
                out ActiveRevisionProposal? candidate) ||
            candidate.Proposal.ProposalId != turn.ProposalId)
        {
            return ToExpired(turn, now);
        }

        if (now >= candidate.Proposal.ExpiresAtUtc)
        {
            _activeProposals.TryRemove(projectId, out _);
            return ToExpired(turn, now);
        }

        if (candidate.Proposal.ExpectedWorkspaceRevision != workspaceRevision)
        {
            _activeProposals.TryRemove(projectId, out _);
            return ToStale(turn, now);
        }

        activeProposal = candidate;
        return turn;
    }

    private static ProjectAgentTurnDto ToFailed(
        ProjectAgentTurnDto turn,
        DateTimeOffset now,
        ProjectWorkspaceErrorCode failureCode)
    {
        return turn with
        {
            UpdatedAtUtc = now,
            AssistantSummary = null,
            ProposalId = null,
            State = ProjectAgentTurnState.Failed,
            FailureCode = failureCode
        };
    }

    private static ProjectAgentTurnDto ToStale(
        ProjectAgentTurnDto turn,
        DateTimeOffset now)
    {
        return turn with
        {
            UpdatedAtUtc = now,
            State = ProjectAgentTurnState.Stale,
            FailureCode = ProjectWorkspaceErrorCode.WorkspaceChanged
        };
    }

    private static ProjectAgentTurnDto ToExpired(
        ProjectAgentTurnDto turn,
        DateTimeOffset now)
    {
        return turn with
        {
            UpdatedAtUtc = now,
            State = ProjectAgentTurnState.Expired,
            FailureCode = ProjectWorkspaceErrorCode.AgentProposalExpired
        };
    }

    private static void PruneConversation(List<ProjectAgentTurnDto> turns)
    {
        while (turns.Count > ProjectAgentConversationRules.MaxStoredTurns ||
            StoredTextLength(turns) >
                ProjectAgentConversationRules.MaxStoredTextLength)
        {
            int removableIndex = turns.FindIndex(value => value.State is not
                (ProjectAgentTurnState.Requesting or
                 ProjectAgentTurnState.ProposalReady));

            if (removableIndex < 0)
            {
                throw new InvalidOperationException(
                    "The Agent conversation capacity cannot be satisfied.");
            }

            turns.RemoveAt(removableIndex);
        }
    }

    private static long StoredTextLength(
        IReadOnlyList<ProjectAgentTurnDto> turns)
    {
        long length = 0;

        foreach (ProjectAgentTurnDto turn in turns)
        {
            length += turn.Target.LabelSnapshot.Length;
            length += turn.UserInstruction.Length;
            length += turn.AssistantSummary?.Length ?? 0;
        }

        return length;
    }

    private void InvalidateConversationForReopen(
        ProjectDocument document,
        ProjectWorkspaceReopenTarget reopenTarget,
        DateTimeOffset now)
    {
        ConversationMutation conversation =
            CreateConversationMutation(document, now);

        for (int index = 0; index < conversation.Turns.Count; index++)
        {
            ProjectAgentTurnDto turn = conversation.Turns[index];
            bool invalidated = reopenTarget switch
            {
                ProjectWorkspaceReopenTarget.Script => turn.Target.Kind is
                    ProjectAgentTargetKind.Shot or
                    ProjectAgentTargetKind.ReferenceAsset or
                    ProjectAgentTargetKind.ShotStage or
                    ProjectAgentTargetKind.ReferenceAssetStage or
                    ProjectAgentTargetKind.Segment or
                    ProjectAgentTargetKind.SegmentStage,
                ProjectWorkspaceReopenTarget.ReferenceAssets =>
                    turn.Target.Kind is
                        ProjectAgentTargetKind.Shot or
                        ProjectAgentTargetKind.ShotStage or
                        ProjectAgentTargetKind.Segment or
                        ProjectAgentTargetKind.SegmentStage,
                ProjectWorkspaceReopenTarget.Shots =>
                    turn.Target.Kind is
                        ProjectAgentTargetKind.Segment or
                        ProjectAgentTargetKind.SegmentStage,
                _ => false
            };

            if (invalidated)
            {
                turn = turn with
                {
                    UpdatedAtUtc = now,
                    ContextState =
                        ProjectAgentContextState.UpstreamInvalidated
                };

                turn = turn.State switch
                {
                    ProjectAgentTurnState.Requesting => ToStale(turn, now),
                    ProjectAgentTurnState.ProposalReady =>
                        ToExpired(turn, now),
                    _ => turn
                };
            }

            conversation.Turns[index] = turn;
        }

        document.AgentConversation =
            ProjectJsonStore.FromAgentConversation(
                conversation.Turns,
                conversation.NextTurnSequence);
    }

    private async Task WriteDocumentNoLockAsync(
        ProjectDocument document,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        document.SchemaVersion = ProjectJsonStore.CurrentSchemaVersion;
        document.UpdatedAtUtc = now;
        await _store.WriteProjectNoLockAsync(document, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task MarkRequestInterruptedBestEffortAsync(
        Guid projectId,
        Guid requestId)
    {
        SemaphoreSlim gate = _store.GetProjectGate(projectId);
        bool entered = false;

        try
        {
            await gate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            entered = true;
            await MarkRequestInterruptedNoLockBestEffortAsync(
                projectId,
                requestId).ConfigureAwait(false);
        }
        catch (ProjectStorageException)
        {
        }
        finally
        {
            if (entered)
            {
                gate.Release();
            }
        }
    }

    private async Task MarkRequestInterruptedNoLockBestEffortAsync(
        Guid projectId,
        Guid requestId)
    {
        try
        {
            ProjectDocument? document = await _store.ReadProjectNoLockAsync(
                projectId,
                CancellationToken.None).ConfigureAwait(false);

            if (document is null)
            {
                return;
            }

            ProjectAgentConversationDto stored =
                ProjectJsonStore.ToAgentConversation(document);
            ProjectAgentTurnDto? original = stored.Turns.FirstOrDefault(
                value => value.Id == requestId);

            if (original is null)
            {
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            ConversationMutation conversation =
                CreateConversationMutation(document, now);
            int turnIndex = conversation.Turns.FindIndex(
                value => value.Id == requestId);

            if (turnIndex < 0)
            {
                return;
            }

            if (conversation.Turns[turnIndex].State ==
                ProjectAgentTurnState.Requesting)
            {
                conversation.Turns[turnIndex] = ToFailed(
                    conversation.Turns[turnIndex],
                    now,
                    ProjectWorkspaceErrorCode.AgentRequestInterrupted);
            }
            else if (original.State == conversation.Turns[turnIndex].State)
            {
                return;
            }

            document.AgentConversation =
                ProjectJsonStore.FromAgentConversation(
                    conversation.Turns,
                    conversation.NextTurnSequence);
            await WriteDocumentNoLockAsync(
                document,
                now,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (ProjectStorageException)
        {
        }
    }

    private PrepareProjectAgentRevisionResult PrepareExistingResult(
        ProjectDocument document,
        ProjectAgentTurnDto existing,
        ProjectAgentTargetDto suppliedTarget,
        string instruction,
        long expectedWorkspaceRevision,
        DateTimeOffset now)
    {
        ConversationView view = CreateConversationView(document, now);
        ProjectAgentTurnDto normalized = view.Conversation.Turns
            .First(value => value.Id == existing.Id);

        if (existing.ExpectedWorkspaceRevision !=
                expectedWorkspaceRevision ||
            !AgentTargetsMatch(existing.Target, suppliedTarget) ||
            !string.Equals(
                existing.UserInstruction,
                instruction,
                StringComparison.Ordinal))
        {
            return new PrepareProjectAgentRevisionResult(
                false,
                view.Conversation,
                view.ActiveProposal?.Proposal,
                Error(
                    ProjectWorkspaceErrorCode.InvalidAgentRequest,
                    "同一 Agent 请求标识不能用于不同内容。"));
        }

        if (normalized.State == ProjectAgentTurnState.ProposalReady &&
            view.ActiveProposal is ActiveRevisionProposal active &&
            active.Proposal.TurnId == normalized.Id)
        {
            return new PrepareProjectAgentRevisionResult(
                true,
                view.Conversation,
                active.Proposal,
                null);
        }

        ProjectWorkspaceError error = normalized.State switch
        {
            ProjectAgentTurnState.Requesting => Error(
                ProjectWorkspaceErrorCode.AgentRequestInProgress,
                "Agent 请求仍在处理中。"),
            ProjectAgentTurnState.Expired => Error(
                ProjectWorkspaceErrorCode.AgentProposalExpired,
                "Agent 修订提案已过期。"),
            ProjectAgentTurnState.Failed when
                normalized.FailureCode is ProjectWorkspaceErrorCode code =>
                    Error(code, "Agent 请求未成功完成。"),
            ProjectAgentTurnState.Stale => Error(
                ProjectWorkspaceErrorCode.WorkspaceChanged,
                "Agent 请求对应的工作台版本已失效。"),
            _ => Error(
                ProjectWorkspaceErrorCode.AgentProposalAlreadyResolved,
                "Agent 请求已经处理。")
        };

        return new PrepareProjectAgentRevisionResult(
            false,
            view.Conversation,
            view.ActiveProposal?.Proposal,
            error);
    }

    private static bool AgentTargetsMatch(
        ProjectAgentTargetDto left,
        ProjectAgentTargetDto right)
    {
        return left.Kind == right.Kind &&
            left.ShotSequence == right.ShotSequence &&
            left.ReferenceAssetId == right.ReferenceAssetId &&
            string.Equals(
                left.LabelSnapshot,
                right.LabelSnapshot,
                StringComparison.Ordinal);
    }

    private PrepareProjectAgentRevisionResult PrepareFailure(
        ProjectDocument document,
        ConversationMutation conversation,
        ProjectWorkspaceError error)
    {
        _activeProposals.TryGetValue(
            document.Id,
            out ActiveRevisionProposal? active);
        return new PrepareProjectAgentRevisionResult(
            false,
            ToConversation(document.Id, conversation.Turns),
            active?.Proposal,
            error);
    }

    private static PrepareProjectAgentRevisionResult PrepareFailure(
        Guid projectId,
        ProjectWorkspaceError error)
    {
        return new PrepareProjectAgentRevisionResult(
            false,
            EmptyConversation(projectId),
            null,
            error);
    }

    private async Task<PrepareProjectAgentRevisionResult>
        PrepareFailureForProjectAsync(
            Guid projectId,
            ProjectWorkspaceError error,
            CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty)
        {
            return PrepareFailure(projectId, error);
        }

        ProjectAgentConversationResult current = await GetConversationAsync(
            projectId,
            cancellationToken).ConfigureAwait(false);
        return new PrepareProjectAgentRevisionResult(
            false,
            current.Conversation,
            current.ActiveProposal,
            current.Error ?? error);
    }

    private static ProjectAgentConversationResult ConversationFailure(
        Guid projectId,
        ProjectWorkspaceError error)
    {
        return ConversationFailure(EmptyConversation(projectId), error);
    }

    private static ProjectAgentConversationResult ConversationFailure(
        ProjectAgentConversationDto conversation,
        ProjectWorkspaceError error)
    {
        return new ProjectAgentConversationResult(
            false,
            conversation,
            null,
            error);
    }

    private async Task<ProjectAgentConversationResult>
        ConversationFailureForProjectAsync(
            Guid projectId,
            ProjectWorkspaceError error,
            CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty)
        {
            return ConversationFailure(projectId, error);
        }

        ProjectAgentConversationResult current = await GetConversationAsync(
            projectId,
            cancellationToken).ConfigureAwait(false);
        return new ProjectAgentConversationResult(
            false,
            current.Conversation,
            current.ActiveProposal,
            current.Error ?? error);
    }

    private async Task<ApplyProjectAgentRevisionResult>
        ApplyFailureForProjectAsync(
            Guid projectId,
            ProjectWorkspaceError error,
            CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty)
        {
            return ApplyFailure(
                WorkspaceState.CreateEmpty(projectId),
                EmptyConversation(projectId),
                error);
        }

        ProjectWorkspaceResult workspace = await GetWorkspaceAsync(
            projectId,
            cancellationToken).ConfigureAwait(false);
        ProjectAgentConversationResult conversation =
            await GetConversationAsync(
                projectId,
                cancellationToken).ConfigureAwait(false);
        return new ApplyProjectAgentRevisionResult(
            false,
            workspace.Workspace,
            conversation.Conversation,
            workspace.Error ?? conversation.Error ?? error);
    }

    private static ApplyProjectAgentRevisionResult ApplyFailure(
        WorkspaceState workspace,
        ProjectAgentConversationDto conversation,
        ProjectWorkspaceError error)
    {
        return new ApplyProjectAgentRevisionResult(
            false,
            workspace.CreateSnapshot(),
            conversation,
            error);
    }

    private static ProjectAgentConversationDto ToConversation(
        Guid projectId,
        IReadOnlyList<ProjectAgentTurnDto> turns)
    {
        return new ProjectAgentConversationDto(
            projectId,
            Array.AsReadOnly(turns.ToArray()));
    }

    private static ProjectAgentConversationDto EmptyConversation(
        Guid projectId)
    {
        return new ProjectAgentConversationDto(
            projectId,
            Array.Empty<ProjectAgentTurnDto>());
    }

    private static ProjectWorkspaceError? ResolvePreparedRevision(
        WorkspaceState current,
        ProjectAgentTargetDto suppliedTarget,
        string instruction,
        WorkbenchModelRequestSnapshot? modelRequest,
        out PreparedRevisionRequest? prepared)
    {
        prepared = null;
        ProjectAgentTargetDto trustedTarget;

        switch (suppliedTarget.Kind)
        {
            case ProjectAgentTargetKind.Script:
            case ProjectAgentTargetKind.ScriptStage:
                if (current.Script is null)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.InvalidAgentTarget,
                        "要修订的剧本不存在。");
                }

                if (current.Stage != ProjectWorkspaceStage.ScriptDraft ||
                    current.IsScriptFrozen)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前阶段的剧本已锁定，不能通过 Agent 修订。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    suppliedTarget.Kind,
                    null,
                    null,
                    suppliedTarget.LabelSnapshot);
                break;

            case ProjectAgentTargetKind.Shot:
                ShotDraftDto? shot = current.Shots.FirstOrDefault(value =>
                    value.Sequence == suppliedTarget.ShotSequence);

                if (shot is null)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.InvalidAgentTarget,
                        "要修订的镜头不存在。");
                }

                if (current.Stage != ProjectWorkspaceStage.ShotDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    !current.AreReferenceAssetsFrozen)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前阶段的镜头已锁定，不能通过 Agent 修订。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.Shot,
                    shot.Sequence,
                    null,
                    suppliedTarget.LabelSnapshot);
                break;

            case ProjectAgentTargetKind.ReferenceAsset:
                ReferenceAssetPromptDto? asset =
                    current.ReferenceAssets.FirstOrDefault(value =>
                        value.Id == suppliedTarget.ReferenceAssetId);

                if (asset is null)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.InvalidAgentTarget,
                        "要修订的参考图设定不存在。");
                }

                if (current.Stage !=
                        ProjectWorkspaceStage.ReferenceAssetsDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    current.AreReferenceAssetsFrozen)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前阶段不能通过 Agent 修订该参考图设定。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ReferenceAsset,
                    null,
                    asset.Id,
                    suppliedTarget.LabelSnapshot);
                break;

            case ProjectAgentTargetKind.ReferenceAssetStage:
                if (current.Stage !=
                        ProjectWorkspaceStage.ReferenceAssetsDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    current.AreReferenceAssetsFrozen)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前参考图设定阶段不能通过 Agent 批量修订。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ReferenceAssetStage,
                    null,
                    null,
                    suppliedTarget.LabelSnapshot);
                break;

            case ProjectAgentTargetKind.ShotStage:
                if (current.Stage != ProjectWorkspaceStage.ShotDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    !current.AreReferenceAssetsFrozen)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前分镜阶段不能通过 Agent 批量修订。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ShotStage,
                    null,
                    null,
                    suppliedTarget.LabelSnapshot);
                break;

            case ProjectAgentTargetKind.Segment:
                SegmentDraftDto? segment = current.Segments.FirstOrDefault(
                    value => value.Id == suppliedTarget.SegmentId);

                if (segment is null)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.SegmentNotFound,
                        "要修订的段落不存在。");
                }

                if (current.Stage != ProjectWorkspaceStage.SegmentDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    !current.AreReferenceAssetsFrozen ||
                    !current.AreShotsFrozen)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前段落阶段不能通过 Agent 修订该段落。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.Segment,
                    null,
                    null,
                    suppliedTarget.LabelSnapshot,
                    segment.Id);
                break;

            case ProjectAgentTargetKind.SegmentStage:
                if (current.Stage != ProjectWorkspaceStage.SegmentDraft ||
                    current.Script is null ||
                    !current.IsScriptFrozen ||
                    !current.AreReferenceAssetsFrozen ||
                    !current.AreShotsFrozen ||
                    current.Segments.Count == 0)
                {
                    return Error(
                        ProjectWorkspaceErrorCode.UpstreamFrozen,
                        "当前段落阶段不能通过 Agent 批量修订。");
                }

                trustedTarget = new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.SegmentStage,
                    null,
                    null,
                    suppliedTarget.LabelSnapshot);
                break;

            default:
                return Error(
                    ProjectWorkspaceErrorCode.InvalidAgentTarget,
                    "Agent 修订目标无效。");
        }

        prepared = new PreparedRevisionRequest(
            Guid.Empty,
            current.WorkspaceRevision,
            trustedTarget,
            instruction,
            modelRequest,
            current.Clone());
        return null;
    }

    private async Task<GeneratedRevision> GenerateRevisionAsync(
        PreparedRevisionRequest prepared,
        CancellationToken cancellationToken)
    {
        WorkspaceState snapshot = prepared.Workspace;

        switch (prepared.Target.Kind)
        {
            case ProjectAgentTargetKind.Script:
            case ProjectAgentTargetKind.ScriptStage:
            {
                ProjectContentAgentResult<ScriptDraftDto> result =
                    await _agent.ReviseScriptAsync(
                        snapshot.Brief,
                        snapshot.Script!,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(
                            result.Failure,
                            prepared.ModelRequest));
                }

                if (ProjectWorkspaceValidation.ValidateScript(
                        result.Value,
                        out ScriptDraftDto? script) is not null ||
                    script is null)
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的剧本修订无效。"));
                }

                if (ProjectWorkspaceValidation.ScriptEquals(
                        snapshot.Script!,
                        script))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 未对目标剧本产生实际修改。"));
                }

                return GeneratedRevision.ForScript(
                    script,
                    $"已准备剧本《{script.Title}》的修订提案。");
            }

            case ProjectAgentTargetKind.Shot:
            {
                ShotDraftDto target = snapshot.Shots.First(value =>
                    value.Sequence == prepared.Target.ShotSequence);
                ProjectContentAgentResult<ShotDraftDto> result =
                    await _agent.ReviseShotAsync(
                        snapshot.Script!,
                        snapshot.Shots,
                        snapshot.ReferenceAssets,
                        target,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(
                            result.Failure,
                            prepared.ModelRequest));
                }

                ShotDraftDto revised = result.Value;

                if (revised.Sequence != target.Sequence ||
                    !string.Equals(
                        revised.TimeRange,
                        target.TimeRange,
                        StringComparison.Ordinal))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 修改了镜头序号或时间范围。"));
                }

                ShotDraftDto[] shots = snapshot.Shots.ToArray();
                shots[target.Sequence - 1] = revised;

                if (ProjectWorkspaceValidation.ValidateShots(
                        shots,
                        out IReadOnlyList<ShotDraftDto> validated,
                        snapshot.Script!.DurationSeconds) is not null)
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的镜头修订无效。"));
                }

                ShotDraftDto validatedShot =
                    validated[target.Sequence - 1];

                if (string.Equals(
                        target.Description,
                        validatedShot.Description,
                        StringComparison.Ordinal) &&
                    string.Equals(
                        target.Prompt,
                        validatedShot.Prompt,
                        StringComparison.Ordinal))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 未对目标镜头产生实际修改。"));
                }

                return GeneratedRevision.ForShot(
                    validatedShot,
                    $"已准备镜头 {target.Sequence:00} 的修订提案。");
            }

            case ProjectAgentTargetKind.ReferenceAsset:
            {
                ReferenceAssetPromptDto target =
                    snapshot.ReferenceAssets.First(value =>
                        value.Id == prepared.Target.ReferenceAssetId);
                ProjectContentAgentResult<ReferenceAssetPromptDto> result =
                    await _agent.ReviseReferenceAssetAsync(
                        snapshot.Brief,
                        snapshot.Script!,
                        snapshot.ReferenceAssets,
                        target,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(
                            result.Failure,
                            prepared.ModelRequest));
                }

                ReferenceAssetPromptDto revised = result.Value;

                if (!ReferenceAssetImmutableFieldsEqual(target, revised))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 修改了参考图设定的稳定标识或附件。"));
                }

                ReferenceAssetPromptDto[] assets =
                    snapshot.ReferenceAssets.ToArray();
                assets[target.Sequence - 1] = revised;

                if (ProjectWorkspaceValidation.ValidateReferenceAssets(
                        assets,
                        snapshot.Shots,
                        out IReadOnlyList<ReferenceAssetPromptDto> validated)
                    is not null)
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的参考图设定修订无效。"));
                }

                if (ProjectWorkspaceValidation.ReferenceAssetsEqual(
                        snapshot.ReferenceAssets,
                        validated))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 未对目标参考图设定产生实际修改。"));
                }

                ReferenceAssetPromptDto validatedAsset =
                    validated[target.Sequence - 1];
                return GeneratedRevision.ForReferenceAsset(
                    validatedAsset,
                    $"已准备参考图设定《{validatedAsset.Name}》的修订提案。");
            }


            case ProjectAgentTargetKind.ReferenceAssetStage:
            {
                ProjectContentAgentResult<IReadOnlyList<ReferenceAssetPromptDto>>
                    result = await _agent.ReviseReferenceAssetsAsync(
                        snapshot.Brief,
                        snapshot.Script!,
                        snapshot.ReferenceAssets,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(result.Failure, prepared.ModelRequest));
                }

                if (ProjectWorkspaceValidation.ValidateReferenceAssets(
                        result.Value,
                        Array.Empty<ShotDraftDto>(),
                        out IReadOnlyList<ReferenceAssetPromptDto> validated)
                    is not null ||
                    ProjectWorkspaceValidation.ReferenceAssetsEqual(
                        snapshot.ReferenceAssets,
                        validated))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的参考图设定阶段修订无效或没有实际变化。"));
                }

                return GeneratedRevision.ForReferenceAssetStage(
                    validated,
                    $"已准备 {validated.Count} 项参考图设定的阶段修订提案。");
            }

            case ProjectAgentTargetKind.ShotStage:
            {
                ProjectContentAgentResult<ShotBreakdownWithReferencesDto>
                    result = await _agent.ReviseShotBreakdownAsync(
                        snapshot.Script!,
                        snapshot.ReferenceAssets,
                        snapshot.Shots,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(result.Failure, prepared.ModelRequest));
                }

                ShotBreakdownWithReferencesDto revised = result.Value;
                if (ProjectWorkspaceValidation.ValidateShots(
                        revised.Shots,
                        out IReadOnlyList<ShotDraftDto> validatedShots,
                        snapshot.Script!.DurationSeconds) is not null)
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse("Agent 返回的分镜阶段修订无效。"));
                }

                IReadOnlyList<ReferenceAssetPromptDto> mappedAssets =
                    MapReferenceAssetShotSequences(
                        snapshot.ReferenceAssets,
                        revised.ReferenceAssetShotSequences);
                if (ProjectWorkspaceValidation.ValidateReferenceAssets(
                        mappedAssets,
                        validatedShots,
                        out IReadOnlyList<ReferenceAssetPromptDto>
                            validatedAssets) is not null ||
                    (ProjectWorkspaceValidation.ShotsEqual(
                        snapshot.Shots,
                        validatedShots) &&
                     ProjectWorkspaceValidation.ReferenceAssetsEqual(
                        snapshot.ReferenceAssets,
                        validatedAssets)))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的分镜阶段修订或引用映射无效或没有实际变化。"));
                }

                return GeneratedRevision.ForShotStage(
                    validatedShots,
                    validatedAssets,
                    $"已准备 {validatedShots.Count} 个镜头及引用映射的阶段修订提案。");
            }

            case ProjectAgentTargetKind.Segment:
            {
                SegmentDraftDto target = snapshot.Segments.First(value =>
                    value.Id == prepared.Target.SegmentId);
                ProjectContentAgentResult<SegmentContentRevisionDto> result =
                    await _agent.ReviseSegmentAsync(
                        snapshot.Script!,
                        snapshot.Shots,
                        snapshot.ReferenceAssets,
                        snapshot.Segments,
                        target,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(result.Failure, prepared.ModelRequest));
                }

                SegmentContentRevisionDto content = result.Value;
                SegmentDraftDto revised = target with
                {
                    GenerationDescription = content.GenerationDescription,
                    VisualDescription = target.VisualDescription,
                    CameraStylePrompt = content.CameraStylePrompt
                };
                SegmentDraftDto[] segments = snapshot.Segments.ToArray();
                segments[target.Sequence - 1] = revised;

                if (snapshot.MaxVideoGenerationDurationSeconds is not int
                        maxDuration ||
                    ProjectWorkspaceValidation.ValidateSegments(
                        snapshot.ProjectId,
                        segments,
                        snapshot.Shots,
                        snapshot.ReferenceAssets,
                        maxDuration,
                        out IReadOnlyList<SegmentDraftDto> validated)
                    is not null ||
                    ProjectWorkspaceValidation.SegmentsEqual(
                        snapshot.Segments,
                        validated))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的段落修订无效或没有实际变化。"));
                }

                return GeneratedRevision.ForSegment(
                    validated[target.Sequence - 1],
                    $"已准备段落 {target.Sequence:00} 的修订提案。");
            }

            case ProjectAgentTargetKind.SegmentStage:
            {
                ProjectContentAgentResult<IReadOnlyList<
                    SegmentContentRevisionDto>> result =
                    await _agent.ReviseSegmentsAsync(
                        snapshot.Script!,
                        snapshot.Shots,
                        snapshot.ReferenceAssets,
                        snapshot.Segments,
                        prepared.Instruction,
                        prepared.ModelRequest,
                        cancellationToken).ConfigureAwait(false);

                if (!result.IsSuccess || result.Value is null)
                {
                    return GeneratedRevision.Failed(
                        MapAgentError(result.Failure, prepared.ModelRequest));
                }

                IReadOnlyList<SegmentDraftDto> merged = MergeSegmentContent(
                    snapshot.Segments,
                    result.Value);

                if (snapshot.MaxVideoGenerationDurationSeconds is not int
                        maxDuration ||
                    ProjectWorkspaceValidation.ValidateSegments(
                        snapshot.ProjectId,
                        merged,
                        snapshot.Shots,
                        snapshot.ReferenceAssets,
                        maxDuration,
                        out IReadOnlyList<SegmentDraftDto> validated)
                    is not null ||
                    ProjectWorkspaceValidation.SegmentsEqual(
                        snapshot.Segments,
                        validated))
                {
                    return GeneratedRevision.Failed(
                        InvalidAgentResponse(
                            "Agent 返回的段落阶段修订无效或没有实际变化。"));
                }

                return GeneratedRevision.ForSegmentStage(
                    validated,
                    $"已准备 {validated.Count} 个段落的阶段修订提案。");
            }

            default:
                return GeneratedRevision.Failed(
                    Error(
                        ProjectWorkspaceErrorCode.InvalidAgentTarget,
                        "Agent 修订目标无效。"));
        }
    }

    private static ProjectWorkspaceError? ApplyGeneratedRevision(
        WorkspaceState current,
        GeneratedRevision generated,
        out WorkspaceState? candidate)
    {
        candidate = current.Clone();

        if (generated.Script is ScriptDraftDto script)
        {
            if (current.Stage != ProjectWorkspaceStage.ScriptDraft ||
                current.Script is null ||
                current.IsScriptFrozen)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "剧本目标已不再可修订。");
            }

            candidate.Script = script;
        }
        else if (generated.Shot is ShotDraftDto shot)
        {
            if (current.Stage != ProjectWorkspaceStage.ShotDraft ||
                current.Script is null ||
                !current.IsScriptFrozen ||
                !current.AreReferenceAssetsFrozen ||
                shot.Sequence <= 0 ||
                shot.Sequence > candidate.Shots.Count)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "镜头目标已不再可修订。");
            }

            candidate.Shots[shot.Sequence - 1] = shot;
        }
        else if (generated.ReferenceAsset is
            ReferenceAssetPromptDto referenceAsset)
        {
            if (current.Stage !=
                    ProjectWorkspaceStage.ReferenceAssetsDraft ||
                current.AreReferenceAssetsFrozen)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "参考图设定目标已不再可修订。");
            }

            int index = candidate.ReferenceAssets.FindIndex(value =>
                value.Id == referenceAsset.Id);

            if (index < 0)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "参考图设定目标已不存在。");
            }

            candidate.ReferenceAssets[index] =
                CopyReferenceAsset(referenceAsset);
        }
        else if (generated.ReferenceAssetStage is
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssetStage)
        {
            if (current.Stage !=
                    ProjectWorkspaceStage.ReferenceAssetsDraft ||
                current.AreReferenceAssetsFrozen)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "参考图设定阶段已不再可修订。");
            }

            candidate.SetReferenceAssets(referenceAssetStage);
        }
        else if (generated.ShotStage is
            IReadOnlyList<ShotDraftDto> shotStage &&
            generated.ShotStageReferenceAssets is
                IReadOnlyList<ReferenceAssetPromptDto> shotStageAssets)
        {
            if (current.Stage != ProjectWorkspaceStage.ShotDraft ||
                !current.AreReferenceAssetsFrozen)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "分镜阶段已不再可修订。");
            }

            candidate.SetShots(shotStage);
            candidate.SetReferenceAssets(shotStageAssets);
        }
        else if (generated.Segment is SegmentDraftDto segment)
        {
            if (current.Stage != ProjectWorkspaceStage.SegmentDraft ||
                !current.AreShotsFrozen)
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "段落目标已不再可修订。");
            }

            int index = candidate.Segments.FindIndex(value =>
                value.Id == segment.Id);

            if (index < 0 ||
                !ProjectWorkspaceValidation.SegmentStructureEquals(
                    candidate.Segments[index],
                    segment))
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "段落目标结构已发生变化。");
            }

            candidate.Segments[index] = CopySegment(segment with
            {
                VisualDescription = candidate.Segments[index]
                    .VisualDescription
            });
        }
        else if (generated.SegmentStage is
            IReadOnlyList<SegmentDraftDto> segmentStage)
        {
            if (current.Stage != ProjectWorkspaceStage.SegmentDraft ||
                !current.AreShotsFrozen ||
                !CanSaveSegmentDraft(current.Segments, segmentStage))
            {
                candidate = null;
                return Error(
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
                    "段落阶段结构已发生变化。");
            }

            SegmentDraftDto[] currentSegments =
                candidate.Segments.ToArray();
            candidate.SetSegments(Array.AsReadOnly(segmentStage
                .Select((segment, index) => segment with
                {
                    VisualDescription = currentSegments[index]
                        .VisualDescription
                })
                .ToArray()));
        }
        else
        {
            candidate = null;
            return InvalidAgentResponse("Agent 修订提案没有候选内容。");
        }

        ProjectWorkspaceDto snapshot = candidate.CreateSnapshot();

        if (ProjectWorkspaceValidation.ValidateWorkspace(
                snapshot,
                out _) is not null)
        {
            candidate = null;
            return InvalidAgentResponse("Agent 修订提案无法形成有效工作台。");
        }

        if (ProjectWorkspaceValidation.WorkspaceContentEquals(
                current.CreateSnapshot(),
                snapshot))
        {
            candidate = null;
            return InvalidAgentResponse("Agent 修订提案没有实际内容变化。");
        }

        return null;
    }

    private readonly record struct AgentRequestKey(
        Guid ProjectId,
        Guid RequestId);

    private sealed record AgentPreparationFingerprint(
        ProjectAgentTargetDto? Target,
        string? Instruction,
        long ExpectedWorkspaceRevision,
        WorkbenchModelRequestSnapshot? ModelRequest);

    private sealed class AgentPreparationEntry
    {
        public AgentPreparationEntry(
            AgentPreparationFingerprint fingerprint,
            Lazy<Task<PrepareProjectAgentRevisionResult>> preparation)
        {
            Fingerprint = fingerprint;
            Preparation = preparation;
        }

        public AgentPreparationFingerprint Fingerprint { get; }

        public Lazy<Task<PrepareProjectAgentRevisionResult>> Preparation
        {
            get;
        }

        public int CleanupStarted;
    }

    private sealed record PreparedRevisionRequest(
        Guid RequestId,
        long ExpectedWorkspaceRevision,
        ProjectAgentTargetDto Target,
        string Instruction,
        WorkbenchModelRequestSnapshot? ModelRequest,
        WorkspaceState Workspace);

    private sealed record ActiveRevisionProposal(
        ProjectAgentRevisionProposalDto Proposal,
        GeneratedRevision Generated);

    private sealed record ConversationView(
        ProjectAgentConversationDto Conversation,
        ActiveRevisionProposal? ActiveProposal);

    private sealed class ConversationMutation
    {
        public ConversationMutation(
            List<ProjectAgentTurnDto> turns,
            long nextTurnSequence)
        {
            Turns = turns;
            NextTurnSequence = nextTurnSequence;
        }

        public List<ProjectAgentTurnDto> Turns { get; }

        public long NextTurnSequence { get; set; }
    }

    private sealed record GeneratedRevision(
        ProjectWorkspaceError? Error,
        string Summary,
        ScriptDraftDto? Script,
        ShotDraftDto? Shot,
        ReferenceAssetPromptDto? ReferenceAsset,
        IReadOnlyList<ShotDraftDto>? ShotStage,
        IReadOnlyList<ReferenceAssetPromptDto>? ReferenceAssetStage,
        IReadOnlyList<ReferenceAssetPromptDto>? ShotStageReferenceAssets,
        SegmentDraftDto? Segment = null,
        IReadOnlyList<SegmentDraftDto>? SegmentStage = null)
    {
        public static GeneratedRevision Failed(ProjectWorkspaceError error)
        {
            return new GeneratedRevision(
                error,
                string.Empty,
                null,
                null,
                null,
                null,
                null,
                null);
        }

        public static GeneratedRevision ForScript(
            ScriptDraftDto script,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                script,
                null,
                null,
                null,
                null,
                null);
        }

        public static GeneratedRevision ForShot(
            ShotDraftDto shot,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                null,
                shot,
                null,
                null,
                null,
                null);
        }

        public static GeneratedRevision ForReferenceAsset(
            ReferenceAssetPromptDto referenceAsset,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                null,
                null,
                referenceAsset,
                null,
                null,
                null);
        }

        public static GeneratedRevision ForReferenceAssetStage(
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                null,
                null,
                null,
                null,
                referenceAssets,
                null);
        }

        public static GeneratedRevision ForShotStage(
            IReadOnlyList<ShotDraftDto> shots,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                null,
                null,
                null,
                shots,
                null,
                referenceAssets);
        }

        public static GeneratedRevision ForSegment(
            SegmentDraftDto segment,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                null,
                null,
                null,
                null,
                null,
                null,
                segment,
                null);
        }

        public static GeneratedRevision ForSegmentStage(
            IReadOnlyList<SegmentDraftDto> segments,
            string summary)
        {
            return new GeneratedRevision(
                null,
                summary,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                segments);
        }

        public ProjectAgentRevisionProposalDto CreateProposal(
            Guid proposalId,
            Guid turnId,
            Guid projectId,
            long expectedWorkspaceRevision,
            ProjectAgentTargetDto target,
            DateTimeOffset createdAtUtc,
            DateTimeOffset expiresAtUtc)
        {
            ShotStageContentDto? proposedShotStage = ShotStage is null ||
                ShotStageReferenceAssets is null
                    ? null
                    : new ShotStageContentDto(
                        ShotStage,
                        Array.AsReadOnly(
                            ShotStageReferenceAssets.Select(asset =>
                                new ReferenceAssetShotUsageDto(
                                    asset.Id,
                                    Array.AsReadOnly(
                                        asset.SourceShotSequences.ToArray())))
                            .ToArray()));

            return new ProjectAgentRevisionProposalDto(
                proposalId,
                turnId,
                projectId,
                expectedWorkspaceRevision,
                target,
                createdAtUtc,
                expiresAtUtc,
                Summary,
                Script,
                Shot,
                ReferenceAsset,
                proposedShotStage,
                ReferenceAssetStage,
                Segment,
                SegmentStage is null
                    ? null
                    : new SegmentStageContentDto(SegmentStage));
        }
    }
}
