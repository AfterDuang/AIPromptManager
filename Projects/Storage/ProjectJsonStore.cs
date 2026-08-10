using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Projects.Storage;

internal sealed class ProjectJsonStore
{
    internal const int CurrentSchemaVersion = 6;
    internal const int LegacySchemaVersionV5 = 5;
    internal const int LegacySchemaVersionV4 = 4;
    internal const int LegacySchemaVersionV3 = 3;
    internal const int LegacySchemaVersionV2 = 2;
    internal const int LegacySchemaVersionV1 = 1;

    private const string ProjectFileName = "project.json";
    private const string BackupFileName = "project.json.bak";
    private const string ReferencesDirectoryName = "references";

    private static readonly Lazy<ProjectJsonStore> DefaultStore = new(
        static () => new ProjectJsonStore(ProjectStorageRootResolver.Resolve()),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _projectGates =
        new();

    private ProjectJsonStore(ProjectStorageInfo storageInfo)
    {
        StorageInfo = storageInfo;
    }

    public ProjectStorageInfo StorageInfo { get; }

    internal static ProjectJsonStore Default => DefaultStore.Value;

    internal static ProjectJsonStore Create(ProjectStorageInfo storageInfo)
    {
        ArgumentNullException.ThrowIfNull(storageInfo);
        return new ProjectJsonStore(storageInfo);
    }

    internal SemaphoreSlim CatalogGate { get; } = new(1, 1);

    internal SemaphoreSlim GetProjectGate(Guid projectId)
    {
        return _projectGates.GetOrAdd(
            projectId,
            static _ => new SemaphoreSlim(1, 1));
    }

    internal async Task<IReadOnlyList<ProjectDocument>> ReadAllNoCatalogLockAsync(
        CancellationToken cancellationToken)
    {
        EnsureAvailable();
        cancellationToken.ThrowIfCancellationRequested();

        string[] directories;

        try
        {
            directories = Directory.GetDirectories(StorageInfo.RootPath);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable("无法枚举本地项目目录。", exception);
        }

        List<ProjectDocument> projects = [];

        foreach (string directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParseExact(
                    Path.GetFileName(directory),
                    "N",
                    out Guid projectId))
            {
                continue;
            }

            SemaphoreSlim gate = GetProjectGate(projectId);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                ProjectDocument? document = await ReadProjectNoLockAsync(
                    projectId,
                    cancellationToken).ConfigureAwait(false);

                if (document is not null)
                {
                    projects.Add(document);
                }
            }
            finally
            {
                gate.Release();
            }
        }

        return projects
            .OrderByDescending(project => project.CreatedAtUtc)
            .ThenBy(project => project.Id)
            .ToArray();
    }

    internal async Task ValidateReadOnlyAsync(
        CancellationToken cancellationToken)
    {
        EnsureAvailable();
        cancellationToken.ThrowIfCancellationRequested();

        string[] directories;

        try
        {
            directories = Directory.GetDirectories(StorageInfo.RootPath);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "无法枚举待验证的本地项目目录。",
                exception);
        }

        foreach (string directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Guid.TryParseExact(
                    Path.GetFileName(directory),
                    "N",
                    out Guid projectId))
            {
                continue;
            }

            string primaryPath = Path.Combine(directory, ProjectFileName);
            string backupPath = Path.Combine(directory, BackupFileName);

            DocumentReadResult primary = await TryReadDocumentAsync(
                primaryPath,
                projectId,
                cancellationToken).ConfigureAwait(false);

            if (primary.Document is not null)
            {
                continue;
            }

            if (primary.ErrorCode is
                ProjectErrorCode.UnsupportedStorageVersion or
                ProjectErrorCode.StorageUnavailable)
            {
                throw new ProjectStorageException(
                    primary.ErrorCode.Value,
                    primary.ErrorCode ==
                        ProjectErrorCode.UnsupportedStorageVersion
                        ? "待验证的项目主文件版本不受支持。"
                        : "待验证的项目主文件不可读取。");
            }

            DocumentReadResult backup = await TryReadDocumentAsync(
                backupPath,
                projectId,
                cancellationToken).ConfigureAwait(false);

            if (backup.Document is not null)
            {
                continue;
            }

            if (!primary.Exists && !backup.Exists)
            {
                continue;
            }

            ProjectErrorCode errorCode =
                backup.ErrorCode == ProjectErrorCode.UnsupportedStorageVersion
                    ? ProjectErrorCode.UnsupportedStorageVersion
                    : backup.ErrorCode == ProjectErrorCode.StorageUnavailable
                        ? ProjectErrorCode.StorageUnavailable
                        : ProjectErrorCode.StorageCorrupted;

            throw new ProjectStorageException(
                errorCode,
                errorCode switch
                {
                    ProjectErrorCode.UnsupportedStorageVersion =>
                        "待验证的项目备份版本不受支持。",
                    ProjectErrorCode.StorageUnavailable =>
                        "待验证的项目主文件或备份不可读取。",
                    _ => "待验证的项目主文件和备份均已损坏或不可读取。"
                });
        }
    }

    internal async Task<ProjectDocument?> ReadProjectNoLockAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        EnsureAvailable();

        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string backupPath = Path.Combine(projectDirectory, BackupFileName);

        DocumentReadResult primary = await TryReadDocumentAsync(
            primaryPath,
            projectId,
            cancellationToken).ConfigureAwait(false);

        if (primary.Document is not null)
        {
            return primary.Document;
        }

        if (primary.ErrorCode is
            ProjectErrorCode.UnsupportedStorageVersion or
            ProjectErrorCode.StorageUnavailable)
        {
            string primaryMessage = primary.ErrorCode ==
                ProjectErrorCode.UnsupportedStorageVersion
                    ? "项目主文件使用了当前版本不支持的存储格式；为避免覆盖，未读取旧备份。"
                    : "项目主文件暂时无法读取。";
            throw new ProjectStorageException(
                primary.ErrorCode.Value,
                primaryMessage);
        }

        DocumentReadResult backup = await TryReadDocumentAsync(
            backupPath,
            projectId,
            cancellationToken).ConfigureAwait(false);

        if (backup.Document is not null)
        {
            if (backup.LegacyDocumentV5 is not null)
            {
                await RestoreLegacyV5PrimaryNoLockAsync(
                    projectId,
                    backup.LegacyDocumentV5,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (backup.LegacyDocumentV4 is not null)
            {
                await RestoreLegacyV4PrimaryNoLockAsync(
                    projectId,
                    backup.LegacyDocumentV4,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (backup.LegacyDocumentV3 is not null)
            {
                await RestoreLegacyV3PrimaryNoLockAsync(
                    projectId,
                    backup.LegacyDocumentV3,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (backup.LegacyDocumentV1 is not null)
            {
                await RestoreLegacyV1PrimaryNoLockAsync(
                    projectId,
                    backup.LegacyDocumentV1,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (backup.LegacyDocumentV2 is not null)
            {
                await RestoreLegacyV2PrimaryNoLockAsync(
                    projectId,
                    backup.LegacyDocumentV2,
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await RestorePrimaryNoLockAsync(
                    projectId,
                    backup.Document,
                    cancellationToken).ConfigureAwait(false);
            }

            return backup.Document;
        }

        if (!primary.Exists && !backup.Exists)
        {
            return null;
        }

        ProjectErrorCode errorCode =
            backup.ErrorCode == ProjectErrorCode.UnsupportedStorageVersion
                ? ProjectErrorCode.UnsupportedStorageVersion
                : backup.ErrorCode == ProjectErrorCode.StorageUnavailable
                    ? ProjectErrorCode.StorageUnavailable
                    : ProjectErrorCode.StorageCorrupted;

        string message = errorCode switch
        {
            ProjectErrorCode.UnsupportedStorageVersion =>
                "项目备份使用了当前版本不支持的存储格式。",
            ProjectErrorCode.StorageUnavailable =>
                "项目备份暂时无法读取。",
            _ => "项目主文件和备份均已损坏或不可读取。"
        };

        throw new ProjectStorageException(errorCode, message);
    }

    internal async Task WriteProjectNoLockAsync(
        ProjectDocument document,
        CancellationToken cancellationToken)
    {
        EnsureAvailable();
        cancellationToken.ThrowIfCancellationRequested();
        ValidateDocument(document, document.Id);

        string projectDirectory = GetProjectDirectoryPath(document.Id);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string backupPath = Path.Combine(projectDirectory, BackupFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".project-{Guid.NewGuid():N}.tmp");
        bool projectDirectoryCreated = false;
        bool writeCommitted = false;

        try
        {
            projectDirectoryCreated = EnsureProjectDirectory(projectDirectory);
            await WriteTemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (File.Exists(primaryPath))
            {
                File.Replace(
                    temporaryPath,
                    primaryPath,
                    backupPath,
                    ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, primaryPath);
            }

            writeCommitted = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ProjectStorageException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable("无法原子保存项目文件。", exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);

            if (projectDirectoryCreated && !writeCommitted)
            {
                TryDeleteEmptyProjectDirectory(projectDirectory);
            }
        }
    }

    internal Task<bool> DeleteProjectDirectoryNoLockAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        EnsureAvailable();
        cancellationToken.ThrowIfCancellationRequested();

        string projectDirectory = GetProjectDirectoryPath(projectId);

        try
        {
            Directory.Delete(projectDirectory, recursive: true);
            return Task.FromResult(true);
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult(false);
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult(false);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable("无法完整删除项目目录。", exception);
        }
    }

    internal static ProjectDocument CreateDocument(
        Guid projectId,
        string name,
        DateTimeOffset timestampUtc)
    {
        return CreateDocumentCore(
            projectId,
            name,
            timestampUtc,
            new ProjectWorkspaceDto(
                projectId,
                ProjectWorkspaceStage.Brief,
                string.Empty,
                null,
                Array.Empty<ShotDraftDto>(),
                Array.Empty<ReferenceAssetPromptDto>(),
                MaxVideoGenerationDurationSeconds: null,
                Array.Empty<SegmentDraftDto>(),
                IsScriptFrozen: false,
                AreReferenceAssetsFrozen: false,
                AreShotsFrozen: false,
                WorkspaceRevision: 1));
    }

    internal static ProjectDocument CreateDocumentFromScript(
        Guid projectId,
        string name,
        DateTimeOffset timestampUtc,
        ScriptDraftDto script)
    {
        ArgumentNullException.ThrowIfNull(script);

        return CreateDocumentCore(
            projectId,
            name,
            timestampUtc,
            new ProjectWorkspaceDto(
                projectId,
                ProjectWorkspaceStage.ScriptDraft,
                string.Empty,
                script,
                Array.Empty<ShotDraftDto>(),
                Array.Empty<ReferenceAssetPromptDto>(),
                MaxVideoGenerationDurationSeconds: null,
                Array.Empty<SegmentDraftDto>(),
                IsScriptFrozen: false,
                AreReferenceAssetsFrozen: false,
                AreShotsFrozen: false,
                WorkspaceRevision: 1));
    }

    internal ProjectWorkspaceDto ToWorkspace(ProjectDocument document)
    {
        StoredWorkspaceDocument stored = document.Workspace;

        ScriptDraftDto? script = stored.Script is null
            ? null
            : new ScriptDraftDto(
                stored.Script.Title,
                stored.Script.DurationSeconds,
                stored.Script.Content);

        ShotDraftDto[] shots = stored.Shots
            .Select(value => new ShotDraftDto(
                value.Sequence,
                value.TimeRange,
                value.Description,
                value.Prompt))
            .ToArray();

        ReferenceAssetPromptDto[] referenceAssets = stored.ReferenceAssets
            .Select(value => new ReferenceAssetPromptDto(
                value.Id,
                value.Sequence,
                value.Kind,
                value.Name,
                value.Description,
                Array.AsReadOnly(value.SourceShotSequences.ToArray()),
                value.Prompt,
                Array.AsReadOnly(value.ReferenceImages
                    .Select(image => new ReferenceImageAttachmentDto(
                        image.Id,
                        image.FileName,
                        ResolveReferenceImageAbsolutePath(
                            document.Id,
                            value.Id,
                            image),
                        image.SizeBytes))
                    .ToArray())))
            .ToArray();

        SegmentDraftDto[] segments = stored.Segments
            .Select(value => new SegmentDraftDto(
                value.Id,
                value.Sequence,
                value.StartSeconds,
                value.EndSeconds,
                value.GenerationDescription,
                Array.AsReadOnly(value.ShotSlices.Select(slice =>
                    new SegmentShotSliceDto(
                        slice.ShotSequence,
                        slice.StartSeconds,
                        slice.EndSeconds)).ToArray()),
                value.CameraStylePrompt,
                Array.AsReadOnly(value.ReferenceAssetIds.ToArray())))
            .ToArray();

        return new ProjectWorkspaceDto(
            document.Id,
            stored.Stage,
            stored.Brief,
            script,
            Array.AsReadOnly(shots),
            Array.AsReadOnly(referenceAssets),
            stored.MaxVideoGenerationDurationSeconds,
            Array.AsReadOnly(segments),
            stored.IsScriptFrozen,
            stored.AreReferenceAssetsFrozen,
            stored.AreShotsFrozen,
            stored.WorkspaceRevision);
    }

    internal static StoredWorkspaceDocument FromWorkspace(
        ProjectWorkspaceDto workspace)
    {
        return new StoredWorkspaceDocument
        {
            Stage = workspace.Stage,
            Brief = workspace.Brief,
            Script = workspace.Script is null
                ? null
                : new StoredScriptDocument
                {
                    Title = workspace.Script.Title,
                    DurationSeconds = workspace.Script.DurationSeconds,
                    Content = workspace.Script.Content
                },
            Shots = workspace.Shots
                .Select(value => new StoredShotDocument
                {
                    Sequence = value.Sequence,
                    TimeRange = value.TimeRange,
                    Description = value.Description,
                    Prompt = value.Prompt
                })
                .ToArray(),
            ReferenceAssets = workspace.ReferenceAssets
                .Select(value => new StoredReferenceAssetDocument
                {
                    Id = value.Id,
                    Sequence = value.Sequence,
                    Kind = value.Kind,
                    Name = value.Name,
                    Description = value.Description,
                    SourceShotSequences = value.SourceShotSequences.ToArray(),
                    Prompt = value.Prompt,
                    ReferenceImages = value.ReferenceImages
                        .Select(image => new StoredReferenceImageDocument
                        {
                            Id = image.Id,
                            FileName = image.FileName,
                            RelativePath = CreateReferenceImageRelativePath(
                                value.Id,
                                image.Id,
                                GetSupportedExtension(image.LocalPath)),
                            SizeBytes = image.SizeBytes
                        })
                        .ToArray()
                })
                .ToArray(),
            MaxVideoGenerationDurationSeconds =
                workspace.MaxVideoGenerationDurationSeconds,
            Segments = workspace.Segments.Select(value =>
                new StoredSegmentDocument
                {
                    Id = value.Id,
                    Sequence = value.Sequence,
                    StartSeconds = value.StartSeconds,
                    EndSeconds = value.EndSeconds,
                    GenerationDescription = value.GenerationDescription,
                    ShotSlices = value.ShotSlices.Select(slice =>
                        new StoredSegmentShotSliceDocument
                        {
                            ShotSequence = slice.ShotSequence,
                            StartSeconds = slice.StartSeconds,
                            EndSeconds = slice.EndSeconds
                        }).ToArray(),
                    CameraStylePrompt = value.CameraStylePrompt,
                    ReferenceAssetIds = value.ReferenceAssetIds.ToArray()
                }).ToArray(),
            IsScriptFrozen = workspace.IsScriptFrozen,
            AreReferenceAssetsFrozen =
                workspace.AreReferenceAssetsFrozen,
            AreShotsFrozen = workspace.AreShotsFrozen,
            WorkspaceRevision = workspace.WorkspaceRevision
        };
    }

    internal static ProjectAgentConversationDto ToAgentConversation(
        ProjectDocument document)
    {
        StoredProjectAgentTurnDocument[] storedTurns =
            document.AgentConversation.Turns;
        ProjectAgentTurnDto[] turns = storedTurns
            .Select(value => new ProjectAgentTurnDto(
                value.Id,
                value.Sequence,
                value.ExpectedWorkspaceRevision,
                value.CreatedAtUtc,
                value.UpdatedAtUtc,
                new ProjectAgentTargetDto(
                    value.Target.Kind,
                    value.Target.ShotSequence,
                    value.Target.ReferenceAssetId,
                    value.Target.LabelSnapshot,
                    value.Target.SegmentId),
                value.UserInstruction,
                value.AssistantSummary,
                value.ProposalId,
                value.State,
                value.ContextState,
                value.FailureCode))
            .ToArray();

        return new ProjectAgentConversationDto(
            document.Id,
            Array.AsReadOnly(turns));
    }

    internal static StoredProjectAgentConversationDocument FromAgentConversation(
        IReadOnlyList<ProjectAgentTurnDto> turns,
        long nextTurnSequence)
    {
        return new StoredProjectAgentConversationDocument
        {
            NextTurnSequence = nextTurnSequence,
            Turns = turns.Select(value => new StoredProjectAgentTurnDocument
            {
                Id = value.Id,
                Sequence = value.Sequence,
                ExpectedWorkspaceRevision =
                    value.ExpectedWorkspaceRevision,
                CreatedAtUtc = value.CreatedAtUtc,
                UpdatedAtUtc = value.UpdatedAtUtc,
                Target = new StoredProjectAgentTargetDocument
                {
                    Kind = value.Target.Kind,
                    ShotSequence = value.Target.ShotSequence,
                    ReferenceAssetId = value.Target.ReferenceAssetId,
                    LabelSnapshot = value.Target.LabelSnapshot,
                    SegmentId = value.Target.SegmentId
                },
                UserInstruction = value.UserInstruction,
                AssistantSummary = value.AssistantSummary,
                ProposalId = value.ProposalId,
                State = value.State,
                ContextState = value.ContextState,
                FailureCode = value.FailureCode
            }).ToArray()
        };
    }

    internal string GetProjectDirectoryPath(Guid projectId)
    {
        EnsureAvailable();
        return Path.Combine(StorageInfo.RootPath, projectId.ToString("N"));
    }

    internal string GetReferencesDirectoryPath(Guid projectId)
    {
        return Path.Combine(
            GetProjectDirectoryPath(projectId),
            ReferencesDirectoryName);
    }

    internal static string CreateReferenceImageRelativePath(
        Guid referenceAssetId,
        Guid imageId,
        string extension)
    {
        string normalizedExtension = NormalizeSupportedExtension(extension)
            ?? throw new ProjectStorageException(
                ProjectErrorCode.StorageCorrupted,
                "参考图附件扩展名无效。");

        return Path.Combine(
            ReferencesDirectoryName,
            referenceAssetId.ToString("N"),
            $"{imageId:N}{normalizedExtension}");
    }

    private static ProjectDocument CreateDocumentCore(
        Guid projectId,
        string name,
        DateTimeOffset timestampUtc,
        ProjectWorkspaceDto workspace)
    {
        return new ProjectDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            Id = projectId,
            Name = name,
            CreatedAtUtc = timestampUtc,
            UpdatedAtUtc = timestampUtc,
            Workspace = FromWorkspace(workspace),
            AgentConversation = new StoredProjectAgentConversationDocument
            {
                NextTurnSequence = 1,
                Turns = []
            }
        };
    }

    private async Task<DocumentReadResult> TryReadDocumentAsync(
        string path,
        Guid expectedProjectId,
        CancellationToken cancellationToken)
    {
        try
        {
            await using FileStream stream = new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16_384,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            using JsonDocument envelope = await JsonDocument.ParseAsync(
                stream,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            SchemaDocumentKind schemaKind =
                GetSchemaDocumentKind(envelope.RootElement);

            if (schemaKind == SchemaDocumentKind.Corrupted)
            {
                return DocumentReadResult.Failed(
                    ProjectErrorCode.StorageCorrupted);
            }

            if (schemaKind == SchemaDocumentKind.Unsupported)
            {
                return DocumentReadResult.Failed(
                    ProjectErrorCode.UnsupportedStorageVersion);
            }

            if (schemaKind == SchemaDocumentKind.LegacyV1)
            {
                LegacyProjectDocumentV1? legacy = JsonSerializer.Deserialize(
                    envelope.RootElement,
                    ProjectJsonSerializerContext.Default.LegacyProjectDocumentV1);

                if (legacy is null)
                {
                    return DocumentReadResult.Failed(
                        ProjectErrorCode.StorageCorrupted);
                }

                ValidateLegacyV1Document(legacy, expectedProjectId);
                ProjectDocument migrated = MigrateLegacyV1Document(legacy);
                ValidateDocument(migrated, expectedProjectId);
                return DocumentReadResult.Success(migrated, legacyV1: legacy);
            }

            if (schemaKind == SchemaDocumentKind.LegacyV5)
            {
                LegacyProjectDocumentV5? legacy = JsonSerializer.Deserialize(
                    envelope.RootElement,
                    ProjectJsonSerializerContext.Default.LegacyProjectDocumentV5);

                if (legacy is null)
                {
                    return DocumentReadResult.Failed(
                        ProjectErrorCode.StorageCorrupted);
                }

                ValidateLegacyV5Document(legacy, expectedProjectId);
                ProjectDocument migrated = MigrateLegacyV5Document(legacy);
                ValidateDocument(migrated, expectedProjectId);
                return DocumentReadResult.Success(migrated, legacyV5: legacy);
            }

            if (schemaKind == SchemaDocumentKind.LegacyV4)
            {
                LegacyProjectDocumentV4? legacy = JsonSerializer.Deserialize(
                    envelope.RootElement,
                    ProjectJsonSerializerContext.Default.LegacyProjectDocumentV4);

                if (legacy is null)
                {
                    return DocumentReadResult.Failed(
                        ProjectErrorCode.StorageCorrupted);
                }

                ValidateLegacyV4Document(legacy, expectedProjectId);
                ProjectDocument migrated = MigrateLegacyV4Document(legacy);
                ValidateDocument(migrated, expectedProjectId);
                return DocumentReadResult.Success(migrated, legacyV4: legacy);
            }

            if (schemaKind == SchemaDocumentKind.LegacyV3)
            {
                LegacyProjectDocumentV3? legacy = JsonSerializer.Deserialize(
                    envelope.RootElement,
                    ProjectJsonSerializerContext.Default.LegacyProjectDocumentV3);

                if (legacy is null)
                {
                    return DocumentReadResult.Failed(
                        ProjectErrorCode.StorageCorrupted);
                }

                ValidateLegacyV3Document(legacy, expectedProjectId);
                ProjectDocument migrated = MigrateLegacyV3Document(legacy);
                ValidateDocument(migrated, expectedProjectId);
                return DocumentReadResult.Success(migrated, legacyV3: legacy);
            }

            if (schemaKind == SchemaDocumentKind.LegacyV2)
            {
                LegacyProjectDocumentV2? legacy = JsonSerializer.Deserialize(
                    envelope.RootElement,
                    ProjectJsonSerializerContext.Default.LegacyProjectDocumentV2);

                if (legacy is null)
                {
                    return DocumentReadResult.Failed(
                        ProjectErrorCode.StorageCorrupted);
                }

                ValidateLegacyV2Document(legacy, expectedProjectId);
                ProjectDocument migrated = MigrateLegacyV2Document(legacy);
                ValidateDocument(migrated, expectedProjectId);
                return DocumentReadResult.Success(migrated, legacyV2: legacy);
            }

            ProjectDocument? document = JsonSerializer.Deserialize(
                envelope.RootElement,
                ProjectJsonSerializerContext.Default.ProjectDocument);

            if (document is null)
            {
                return DocumentReadResult.Failed(
                    ProjectErrorCode.StorageCorrupted);
            }

            ValidateDocument(document, expectedProjectId);
            return DocumentReadResult.Success(document);
        }
        catch (FileNotFoundException)
        {
            return DocumentReadResult.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            return DocumentReadResult.Missing;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ProjectStorageException exception)
        {
            return DocumentReadResult.Failed(exception.ErrorCode);
        }
        catch (JsonException)
        {
            return DocumentReadResult.Failed(ProjectErrorCode.StorageCorrupted);
        }
        catch (Exception exception)
            when (exception is NullReferenceException or
                ArgumentNullException or InvalidOperationException)
        {
            return DocumentReadResult.Failed(ProjectErrorCode.StorageCorrupted);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            return DocumentReadResult.Failed(ProjectErrorCode.StorageUnavailable);
        }
    }

    private static SchemaDocumentKind GetSchemaDocumentKind(
        JsonElement rootElement)
    {
        if (rootElement.ValueKind != JsonValueKind.Object)
        {
            return SchemaDocumentKind.Corrupted;
        }

        int versionPropertyCount = 0;
        int schemaVersion = 0;
        bool hasConfirmedNumericVersion = false;

        foreach (JsonProperty property in rootElement.EnumerateObject())
        {
            if (!property.NameEquals("schemaVersion"))
            {
                continue;
            }

            versionPropertyCount++;
            hasConfirmedNumericVersion =
                property.Value.ValueKind == JsonValueKind.Number &&
                property.Value.TryGetInt32(out schemaVersion);
        }

        if (versionPropertyCount == 0)
        {
            return SchemaDocumentKind.Corrupted;
        }

        if (versionPropertyCount != 1 || !hasConfirmedNumericVersion)
        {
            return SchemaDocumentKind.Unsupported;
        }

        return schemaVersion switch
        {
            CurrentSchemaVersion => SchemaDocumentKind.Current,
            LegacySchemaVersionV5 => SchemaDocumentKind.LegacyV5,
            LegacySchemaVersionV4 => SchemaDocumentKind.LegacyV4,
            LegacySchemaVersionV3 => SchemaDocumentKind.LegacyV3,
            LegacySchemaVersionV2 => SchemaDocumentKind.LegacyV2,
            LegacySchemaVersionV1 => SchemaDocumentKind.LegacyV1,
            _ => SchemaDocumentKind.Unsupported
        };
    }

    private async Task RestoreLegacyV5PrimaryNoLockAsync(
        Guid projectId,
        LegacyProjectDocumentV5 document,
        CancellationToken cancellationToken)
    {
        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".legacy-v5-recovery-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(projectDirectory);
            await WriteLegacyV5TemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            ReplaceOrMoveWithoutBackup(temporaryPath, primaryPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "已读取有效的 schema v5 备份，但无法恢复项目主文件。",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task RestoreLegacyV4PrimaryNoLockAsync(
        Guid projectId,
        LegacyProjectDocumentV4 document,
        CancellationToken cancellationToken)
    {
        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".legacy-v4-recovery-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(projectDirectory);
            await WriteLegacyV4TemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            ReplaceOrMoveWithoutBackup(temporaryPath, primaryPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "已读取有效的 schema v4 备份，但无法恢复项目主文件。",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task RestorePrimaryNoLockAsync(
        Guid projectId,
        ProjectDocument document,
        CancellationToken cancellationToken)
    {
        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".recovery-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(projectDirectory);
            await WriteTemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            ReplaceOrMoveWithoutBackup(temporaryPath, primaryPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "已读取有效备份，但无法恢复项目主文件。",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task RestoreLegacyV3PrimaryNoLockAsync(
        Guid projectId,
        LegacyProjectDocumentV3 document,
        CancellationToken cancellationToken)
    {
        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".legacy-v3-recovery-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(projectDirectory);
            await WriteLegacyV3TemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            ReplaceOrMoveWithoutBackup(temporaryPath, primaryPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "已读取有效的 schema v3 备份，但无法恢复项目主文件。",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task RestoreLegacyV2PrimaryNoLockAsync(
        Guid projectId,
        LegacyProjectDocumentV2 document,
        CancellationToken cancellationToken)
    {
        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".legacy-v2-recovery-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(projectDirectory);
            await WriteLegacyV2TemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            ReplaceOrMoveWithoutBackup(temporaryPath, primaryPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "已读取有效的 schema v2 备份，但无法恢复项目主文件。",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private async Task RestoreLegacyV1PrimaryNoLockAsync(
        Guid projectId,
        LegacyProjectDocumentV1 document,
        CancellationToken cancellationToken)
    {
        string projectDirectory = GetProjectDirectoryPath(projectId);
        string primaryPath = Path.Combine(projectDirectory, ProjectFileName);
        string temporaryPath = Path.Combine(
            projectDirectory,
            $".legacy-v1-recovery-{Guid.NewGuid():N}.tmp");

        try
        {
            Directory.CreateDirectory(projectDirectory);
            await WriteLegacyV1TemporaryFileAsync(
                temporaryPath,
                document,
                cancellationToken).ConfigureAwait(false);
            ReplaceOrMoveWithoutBackup(temporaryPath, primaryPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw StorageUnavailable(
                "已读取有效的 schema v1 备份，但无法恢复项目主文件。",
                exception);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private static void ReplaceOrMoveWithoutBackup(
        string temporaryPath,
        string primaryPath)
    {
        if (File.Exists(primaryPath))
        {
            File.Replace(
                temporaryPath,
                primaryPath,
                destinationBackupFileName: null,
                ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporaryPath, primaryPath);
        }
    }

    private static async Task WriteTemporaryFileAsync(
        string path,
        ProjectDocument document,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = CreateTemporaryWriteStream(path);
        await JsonSerializer.SerializeAsync(
            stream,
            document,
            ProjectJsonSerializerContext.Default.ProjectDocument,
            cancellationToken).ConfigureAwait(false);
        await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteLegacyV3TemporaryFileAsync(
        string path,
        LegacyProjectDocumentV3 document,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = CreateTemporaryWriteStream(path);
        await JsonSerializer.SerializeAsync(
            stream,
            document,
            ProjectJsonSerializerContext.Default.LegacyProjectDocumentV3,
            cancellationToken).ConfigureAwait(false);
        await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteLegacyV4TemporaryFileAsync(
        string path,
        LegacyProjectDocumentV4 document,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = CreateTemporaryWriteStream(path);
        await JsonSerializer.SerializeAsync(
            stream,
            document,
            ProjectJsonSerializerContext.Default.LegacyProjectDocumentV4,
            cancellationToken).ConfigureAwait(false);
        await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteLegacyV5TemporaryFileAsync(
        string path,
        LegacyProjectDocumentV5 document,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = CreateTemporaryWriteStream(path);
        await JsonSerializer.SerializeAsync(
            stream,
            document,
            ProjectJsonSerializerContext.Default.LegacyProjectDocumentV5,
            cancellationToken).ConfigureAwait(false);
        await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteLegacyV2TemporaryFileAsync(
        string path,
        LegacyProjectDocumentV2 document,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = CreateTemporaryWriteStream(path);
        await JsonSerializer.SerializeAsync(
            stream,
            document,
            ProjectJsonSerializerContext.Default.LegacyProjectDocumentV2,
            cancellationToken).ConfigureAwait(false);
        await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteLegacyV1TemporaryFileAsync(
        string path,
        LegacyProjectDocumentV1 document,
        CancellationToken cancellationToken)
    {
        await using FileStream stream = CreateTemporaryWriteStream(path);
        await JsonSerializer.SerializeAsync(
            stream,
            document,
            ProjectJsonSerializerContext.Default.LegacyProjectDocumentV1,
            cancellationToken).ConfigureAwait(false);
        await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    private static FileStream CreateTemporaryWriteStream(string path)
    {
        return new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 16_384,
            FileOptions.Asynchronous | FileOptions.SequentialScan |
                FileOptions.WriteThrough);
    }

    private static async Task FlushToDiskAsync(
        FileStream stream,
        CancellationToken cancellationToken)
    {
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private void ValidateDocument(
        ProjectDocument document,
        Guid expectedProjectId)
    {
        ValidateMetadata(
            document.SchemaVersion,
            CurrentSchemaVersion,
            document.Id,
            expectedProjectId,
            document.Name,
            document.CreatedAtUtc,
            document.UpdatedAtUtc,
            document.Workspace);

        ValidateStoredReferenceImages(document);

        ProjectWorkspaceDto workspace;

        try
        {
            workspace = ToWorkspace(document);
        }
        catch (Exception exception)
            when (exception is NullReferenceException or
                ArgumentNullException or InvalidOperationException)
        {
            throw new ProjectStorageException(
                ProjectErrorCode.StorageCorrupted,
                "项目工作台数据不完整。",
                exception);
        }

        if (ProjectWorkspaceValidation.ValidateWorkspace(
                workspace,
                out _) is not null)
        {
            throw new ProjectStorageException(
                ProjectErrorCode.StorageCorrupted,
                "项目工作台数据无效。");
        }

        if (document.AgentConversation is null ||
            document.AgentConversation.Turns is null)
        {
            throw Corrupted("项目 Agent 对话数据不完整。");
        }

        ProjectAgentConversationDto conversation;

        try
        {
            conversation = ToAgentConversation(document);
        }
        catch (Exception exception)
            when (exception is NullReferenceException or
                ArgumentNullException or InvalidOperationException)
        {
            throw new ProjectStorageException(
                ProjectErrorCode.StorageCorrupted,
                "项目 Agent 对话数据不完整。",
                exception);
        }

        if (ProjectWorkspaceValidation.ValidateAgentConversation(
                document.Id,
                conversation.Turns,
                out _) is not null)
        {
            throw Corrupted("项目 Agent 对话数据无效。");
        }

        long lastSequence = conversation.Turns.Count == 0
            ? 0
            : conversation.Turns[^1].Sequence;

        if (document.AgentConversation.NextTurnSequence < 1 ||
            document.AgentConversation.NextTurnSequence <= lastSequence)
        {
            throw Corrupted("项目 Agent 对话序号无效。");
        }
    }

    private void ValidateStoredReferenceImages(ProjectDocument document)
    {
        StoredReferenceAssetDocument[]? assets =
            document.Workspace.ReferenceAssets;

        if (document.Workspace.Brief is null ||
            document.Workspace.Shots is null ||
            assets is null)
        {
            throw Corrupted("项目工作台数据不完整。");
        }

        HashSet<Guid> assetIds = [];
        HashSet<Guid> imageIds = [];

        foreach (StoredReferenceAssetDocument asset in assets)
        {
            if (asset is null ||
                asset.Id == Guid.Empty ||
                !assetIds.Add(asset.Id) ||
                asset.SourceShotSequences is null ||
                asset.ReferenceImages is null)
            {
                throw Corrupted("参考图设定存储数据无效。");
            }

            foreach (StoredReferenceImageDocument image in asset.ReferenceImages)
            {
                if (image is null ||
                    image.Id == Guid.Empty ||
                    !imageIds.Add(image.Id) ||
                    !IsLeafFileName(image.FileName) ||
                    image.SizeBytes <= 0 ||
                    image.SizeBytes > ReferenceImageRules.MaxImageBytes)
                {
                    throw Corrupted("参考图附件元数据无效。");
                }

                string extension = GetSupportedExtension(image.RelativePath);
                string expectedRelativePath = CreateReferenceImageRelativePath(
                    asset.Id,
                    image.Id,
                    extension);

                if (!string.Equals(
                        image.RelativePath,
                        expectedRelativePath,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw Corrupted("参考图附件路径不是安全的项目相对路径。");
                }

                _ = ResolveReferenceImageAbsolutePath(
                    document.Id,
                    asset.Id,
                    image);
            }
        }
    }

    private void ValidateLegacyV3Document(
        LegacyProjectDocumentV3 document,
        Guid expectedProjectId)
    {
        ValidateMetadata(
            document.SchemaVersion,
            LegacySchemaVersionV3,
            document.Id,
            expectedProjectId,
            document.Name,
            document.CreatedAtUtc,
            document.UpdatedAtUtc,
            document.Workspace);

        LegacyStoredWorkspaceDocumentV3 stored = document.Workspace;
        if (stored.Brief is null ||
            stored.Shots is null ||
            stored.ReferenceAssets is null ||
            !Enum.IsDefined(stored.Stage))
        {
            throw Corrupted("schema v3 项目工作台数据不完整。");
        }

        bool shapeIsValid = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV3.Brief =>
                stored.Script is null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV3.ScriptDraft =>
                stored.Script is not null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV3.ShotDraft =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.ReferenceAssets.Length == 0 &&
                stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV3.ReferenceAssetsReady =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.IsScriptFrozen &&
                stored.AreShotsFrozen,
            _ => false
        };

        if (!shapeIsValid)
        {
            throw Corrupted("schema v3 项目工作台阶段无效。");
        }

        ProjectDocument migrated = MigrateLegacyV3Document(document);
        ValidateDocument(migrated, expectedProjectId);
    }

    private void ValidateLegacyV5Document(
        LegacyProjectDocumentV5 document,
        Guid expectedProjectId)
    {
        ValidateMetadata(
            document.SchemaVersion,
            LegacySchemaVersionV5,
            document.Id,
            expectedProjectId,
            document.Name,
            document.CreatedAtUtc,
            document.UpdatedAtUtc,
            document.Workspace);

        LegacyStoredWorkspaceDocumentV5 stored = document.Workspace;

        if (stored.Brief is null ||
            stored.Shots is null ||
            stored.ReferenceAssets is null ||
            document.AgentConversation is null ||
            document.AgentConversation.Turns is null ||
            !Enum.IsDefined(stored.Stage))
        {
            throw Corrupted("schema v5 项目数据不完整。");
        }

        bool shapeIsValid = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV5.Brief =>
                stored.Script is null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreReferenceAssetsFrozen,
            LegacyProjectWorkspaceStageV5.ScriptDraft =>
                stored.Script is not null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreReferenceAssetsFrozen,
            LegacyProjectWorkspaceStageV5.ReferenceAssetsDraft =>
                stored.Script is not null &&
                stored.Shots.Length == 0 &&
                stored.IsScriptFrozen &&
                !stored.AreReferenceAssetsFrozen,
            LegacyProjectWorkspaceStageV5.ShotDraft =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.IsScriptFrozen &&
                stored.AreReferenceAssetsFrozen,
            _ => false
        };

        if (!shapeIsValid)
        {
            throw Corrupted("schema v5 项目工作台阶段无效。");
        }

        if (document.AgentConversation.Turns.Any(turn =>
                turn is null ||
                turn.Target is null ||
                turn.Target.SegmentId is not null ||
                (int)turn.Target.Kind < (int)ProjectAgentTargetKind.Script ||
                (int)turn.Target.Kind >
                    (int)ProjectAgentTargetKind.ShotStage))
        {
            throw Corrupted("schema v5 项目 Agent 目标无效。");
        }

        ProjectDocument migrated = MigrateLegacyV5Document(document);
        ValidateDocument(migrated, expectedProjectId);
    }

    private void ValidateLegacyV4Document(
        LegacyProjectDocumentV4 document,
        Guid expectedProjectId)
    {
        ValidateMetadata(
            document.SchemaVersion,
            LegacySchemaVersionV4,
            document.Id,
            expectedProjectId,
            document.Name,
            document.CreatedAtUtc,
            document.UpdatedAtUtc,
            document.Workspace);

        LegacyStoredWorkspaceDocumentV4 stored = document.Workspace;
        if (stored.Brief is null ||
            stored.Shots is null ||
            stored.ReferenceAssets is null ||
            document.AgentConversation is null ||
            document.AgentConversation.Turns is null ||
            !Enum.IsDefined(stored.Stage))
        {
            throw Corrupted("schema v4 项目数据不完整。");
        }

        bool shapeIsValid = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV4.Brief =>
                stored.Script is null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV4.ScriptDraft =>
                stored.Script is not null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV4.ShotDraft =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.ReferenceAssets.Length == 0 &&
                stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV4.ReferenceAssetsReady =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.IsScriptFrozen &&
                stored.AreShotsFrozen,
            _ => false
        };

        if (!shapeIsValid)
        {
            throw Corrupted("schema v4 项目工作台阶段无效。");
        }

        if (document.AgentConversation.Turns.Any(turn =>
                turn is null ||
                turn.Target is null ||
                (int)turn.Target.Kind < (int)ProjectAgentTargetKind.Script ||
                (int)turn.Target.Kind >
                    (int)ProjectAgentTargetKind.ReferenceAsset))
        {
            throw Corrupted("schema v4 项目 Agent 目标无效。");
        }

        ProjectDocument migrated = MigrateLegacyV4Document(document);
        ValidateDocument(migrated, expectedProjectId);
    }

    private void ValidateLegacyV2Document(
        LegacyProjectDocumentV2 document,
        Guid expectedProjectId)
    {
        ValidateMetadata(
            document.SchemaVersion,
            LegacySchemaVersionV2,
            document.Id,
            expectedProjectId,
            document.Name,
            document.CreatedAtUtc,
            document.UpdatedAtUtc,
            document.Workspace);

        LegacyStoredWorkspaceDocumentV2 stored = document.Workspace;

        if (stored.Brief is null ||
            stored.Shots is null ||
            stored.ReferenceAssets is null ||
            stored.LegacyShotImagePrompts is null ||
            !Enum.IsDefined(stored.Stage))
        {
            throw Corrupted("schema v2 项目工作台数据不完整。");
        }

        bool shapeIsValid = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV2.Brief =>
                stored.Script is null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV2.ScriptDraft =>
                stored.Script is not null &&
                stored.Shots.Length == 0 &&
                stored.ReferenceAssets.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV2.ShotDraft =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.ReferenceAssets.Length == 0 &&
                stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV2.ReferenceAssetsReady =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.IsScriptFrozen &&
                stored.AreShotsFrozen,
            _ => false
        };

        if (!shapeIsValid || !AreLegacyPromptsStructurallyValid(
                stored.LegacyShotImagePrompts))
        {
            throw Corrupted("schema v2 项目工作台阶段或旧版数据无效。");
        }

        ProjectDocument migrated = MigrateLegacyV2Document(document);
        ValidateDocument(migrated, expectedProjectId);
    }

    private void ValidateLegacyV1Document(
        LegacyProjectDocumentV1 document,
        Guid expectedProjectId)
    {
        ValidateMetadata(
            document.SchemaVersion,
            LegacySchemaVersionV1,
            document.Id,
            expectedProjectId,
            document.Name,
            document.CreatedAtUtc,
            document.UpdatedAtUtc,
            document.Workspace);

        LegacyStoredWorkspaceDocumentV1 stored = document.Workspace;

        if (stored.Brief is null ||
            stored.Shots is null ||
            stored.ImagePrompts is null ||
            !Enum.IsDefined(stored.Stage))
        {
            throw Corrupted("schema v1 项目工作台数据不完整。");
        }

        bool shapeIsValid = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV1.Brief =>
                stored.Script is null &&
                stored.Shots.Length == 0 &&
                stored.ImagePrompts.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV1.ScriptDraft =>
                stored.Script is not null &&
                stored.Shots.Length == 0 &&
                stored.ImagePrompts.Length == 0 &&
                !stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV1.ShotDraft =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.ImagePrompts.Length == 0 &&
                stored.IsScriptFrozen &&
                !stored.AreShotsFrozen,
            LegacyProjectWorkspaceStageV1.ImagePromptsReady =>
                stored.Script is not null &&
                stored.Shots.Length > 0 &&
                stored.ImagePrompts.Length > 0 &&
                stored.IsScriptFrozen &&
                stored.AreShotsFrozen,
            _ => false
        };

        if (!shapeIsValid ||
            !AreLegacyPromptsStructurallyValid(stored.ImagePrompts) ||
            (stored.Stage == LegacyProjectWorkspaceStageV1.ImagePromptsReady &&
                !LegacyPromptsCoverShots(
                    stored.ImagePrompts,
                    stored.Shots.Length)))
        {
            throw Corrupted("schema v1 项目工作台阶段或图片提示词无效。");
        }

        ProjectDocument migrated = MigrateLegacyV1Document(document);
        ValidateDocument(migrated, expectedProjectId);
    }

    private static void ValidateMetadata(
        int schemaVersion,
        int expectedSchemaVersion,
        Guid projectId,
        Guid expectedProjectId,
        string? name,
        DateTimeOffset createdAtUtc,
        DateTimeOffset updatedAtUtc,
        object? workspace)
    {
        if (schemaVersion != expectedSchemaVersion)
        {
            throw new ProjectStorageException(
                ProjectErrorCode.UnsupportedStorageVersion,
                "项目文件使用了当前版本不支持的存储格式。");
        }

        if (projectId == Guid.Empty ||
            projectId != expectedProjectId ||
            !IsValidName(name) ||
            createdAtUtc == default ||
            updatedAtUtc == default ||
            createdAtUtc.Offset != TimeSpan.Zero ||
            updatedAtUtc.Offset != TimeSpan.Zero ||
            updatedAtUtc < createdAtUtc ||
            workspace is null)
        {
            throw Corrupted("项目文件的元数据无效。");
        }
    }

    private static ProjectDocument MigrateLegacyV3Document(
        LegacyProjectDocumentV3 document)
    {
        LegacyStoredWorkspaceDocumentV3 stored = document.Workspace;

        return new ProjectDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            Id = document.Id,
            Name = document.Name,
            CreatedAtUtc = document.CreatedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            Workspace = new StoredWorkspaceDocument
            {
                Stage = stored.Stage switch
                {
                    LegacyProjectWorkspaceStageV3.Brief =>
                        ProjectWorkspaceStage.Brief,
                    LegacyProjectWorkspaceStageV3.ScriptDraft =>
                        ProjectWorkspaceStage.ScriptDraft,
                    LegacyProjectWorkspaceStageV3.ShotDraft or
                    LegacyProjectWorkspaceStageV3.ReferenceAssetsReady =>
                        ProjectWorkspaceStage.ShotDraft,
                    _ => throw Corrupted("schema v3 工作台阶段无效。")
                },
                Brief = stored.Brief,
                Script = stored.Script is null
                    ? null
                    : new StoredScriptDocument
                    {
                        Title = stored.Script.Title,
                        DurationSeconds = stored.Script.DurationSeconds,
                        Content = stored.Script.Content
                    },
                Shots = stored.Shots.Select(value => new StoredShotDocument
                {
                    Sequence = value.Sequence,
                    TimeRange = value.TimeRange,
                    Description = value.Description,
                    Prompt = value.Prompt
                }).ToArray(),
                ReferenceAssets = stored.ReferenceAssets.Select(value =>
                    new StoredReferenceAssetDocument
                    {
                        Id = value.Id,
                        Sequence = value.Sequence,
                        Kind = value.Kind,
                        Name = value.Name,
                        Description = value.Description,
                        SourceShotSequences =
                            value.SourceShotSequences.ToArray(),
                        Prompt = value.Prompt,
                        ReferenceImages = value.ReferenceImages.Select(image =>
                            new StoredReferenceImageDocument
                            {
                                Id = image.Id,
                                FileName = image.FileName,
                                RelativePath = image.RelativePath,
                                SizeBytes = image.SizeBytes
                            }).ToArray()
                    }).ToArray(),
                MaxVideoGenerationDurationSeconds = null,
                Segments = [],
                IsScriptFrozen = stored.IsScriptFrozen,
                AreReferenceAssetsFrozen = stored.Stage is
                    LegacyProjectWorkspaceStageV3.ShotDraft or
                    LegacyProjectWorkspaceStageV3.ReferenceAssetsReady,
                AreShotsFrozen = false,
                WorkspaceRevision = 0
            },
            AgentConversation = new StoredProjectAgentConversationDocument
            {
                NextTurnSequence = 1,
                Turns = []
            }
        };
    }

    private static ProjectDocument MigrateLegacyV5Document(
        LegacyProjectDocumentV5 document)
    {
        LegacyStoredWorkspaceDocumentV5 stored = document.Workspace;
        ProjectWorkspaceStage stage = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV5.Brief =>
                ProjectWorkspaceStage.Brief,
            LegacyProjectWorkspaceStageV5.ScriptDraft =>
                ProjectWorkspaceStage.ScriptDraft,
            LegacyProjectWorkspaceStageV5.ReferenceAssetsDraft =>
                ProjectWorkspaceStage.ReferenceAssetsDraft,
            LegacyProjectWorkspaceStageV5.ShotDraft =>
                ProjectWorkspaceStage.ShotDraft,
            _ => throw Corrupted("schema v5 工作台阶段无效。")
        };

        return new ProjectDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            Id = document.Id,
            Name = document.Name,
            CreatedAtUtc = document.CreatedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            Workspace = new StoredWorkspaceDocument
            {
                Stage = stage,
                Brief = stored.Brief,
                Script = stored.Script,
                Shots = stored.Shots,
                ReferenceAssets = stored.ReferenceAssets,
                MaxVideoGenerationDurationSeconds = null,
                Segments = [],
                IsScriptFrozen = stored.IsScriptFrozen,
                AreReferenceAssetsFrozen =
                    stored.AreReferenceAssetsFrozen,
                AreShotsFrozen = false,
                WorkspaceRevision = stored.WorkspaceRevision
            },
            AgentConversation = document.AgentConversation
        };
    }

    private static ProjectDocument MigrateLegacyV4Document(
        LegacyProjectDocumentV4 document)
    {
        LegacyStoredWorkspaceDocumentV4 stored = document.Workspace;
        ProjectWorkspaceStage stage = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV4.Brief =>
                ProjectWorkspaceStage.Brief,
            LegacyProjectWorkspaceStageV4.ScriptDraft =>
                ProjectWorkspaceStage.ScriptDraft,
            LegacyProjectWorkspaceStageV4.ShotDraft or
            LegacyProjectWorkspaceStageV4.ReferenceAssetsReady =>
                ProjectWorkspaceStage.ShotDraft,
            _ => throw Corrupted("schema v4 工作台阶段无效。")
        };

        return new ProjectDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            Id = document.Id,
            Name = document.Name,
            CreatedAtUtc = document.CreatedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            Workspace = new StoredWorkspaceDocument
            {
                Stage = stage,
                Brief = stored.Brief,
                Script = stored.Script,
                Shots = stored.Shots,
                ReferenceAssets = stored.ReferenceAssets,
                MaxVideoGenerationDurationSeconds = null,
                Segments = [],
                IsScriptFrozen = stage == ProjectWorkspaceStage.ShotDraft,
                AreReferenceAssetsFrozen =
                    stage == ProjectWorkspaceStage.ShotDraft,
                AreShotsFrozen = false,
                WorkspaceRevision = stored.WorkspaceRevision
            },
            AgentConversation = document.AgentConversation
        };
    }

    private static ProjectDocument MigrateLegacyV2Document(
        LegacyProjectDocumentV2 document)
    {
        LegacyStoredWorkspaceDocumentV2 stored = document.Workspace;
        ScriptDraftDto? script = stored.Script is null
            ? null
            : new ScriptDraftDto(
                stored.Script.Title,
                stored.Script.DurationSeconds,
                stored.Script.Content);

        ShotDraftDto[] shots = stored.Shots
            .Select(value => new ShotDraftDto(
                value.Sequence,
                value.TimeRange,
                value.Description,
                value.Prompt))
            .ToArray();

        ReferenceAssetPromptDto[] assets = stored.ReferenceAssets
            .Select(value => new ReferenceAssetPromptDto(
                CreateDeterministicLegacyAssetId(
                    document.Id,
                    value.Sequence),
                value.Sequence,
                (ReferenceAssetKind)(int)value.Kind,
                value.Name,
                value.Description,
                Array.AsReadOnly(value.SourceShotSequences.ToArray()),
                value.Prompt,
                Array.Empty<ReferenceImageAttachmentDto>()))
            .ToArray();

        ProjectWorkspaceStage stage = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV2.Brief =>
                ProjectWorkspaceStage.Brief,
            LegacyProjectWorkspaceStageV2.ScriptDraft =>
                ProjectWorkspaceStage.ScriptDraft,
            LegacyProjectWorkspaceStageV2.ShotDraft or
            LegacyProjectWorkspaceStageV2.ReferenceAssetsReady =>
                ProjectWorkspaceStage.ShotDraft,
            _ => throw Corrupted("schema v2 工作台阶段无效。")
        };

        ProjectWorkspaceDto workspace = new(
            document.Id,
            stage,
            stored.Brief,
            script,
            Array.AsReadOnly(shots),
            Array.AsReadOnly(assets),
            MaxVideoGenerationDurationSeconds: null,
            Array.Empty<SegmentDraftDto>(),
            IsScriptFrozen: stage == ProjectWorkspaceStage.ShotDraft,
            AreReferenceAssetsFrozen:
                stage == ProjectWorkspaceStage.ShotDraft,
            AreShotsFrozen: false,
            WorkspaceRevision: 0);

        return new ProjectDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            Id = document.Id,
            Name = document.Name,
            CreatedAtUtc = document.CreatedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            Workspace = FromWorkspace(workspace),
            AgentConversation = new StoredProjectAgentConversationDocument
            {
                NextTurnSequence = 1,
                Turns = []
            }
        };
    }

    private static ProjectDocument MigrateLegacyV1Document(
        LegacyProjectDocumentV1 document)
    {
        LegacyStoredWorkspaceDocumentV1 stored = document.Workspace;
        ScriptDraftDto? script = stored.Script is null
            ? null
            : new ScriptDraftDto(
                stored.Script.Title,
                stored.Script.DurationSeconds,
                stored.Script.Content);

        ShotDraftDto[] shots = stored.Shots
            .Select(value => new ShotDraftDto(
                value.Sequence,
                value.TimeRange,
                value.Description,
                value.Prompt))
            .ToArray();

        ProjectWorkspaceStage stage = stored.Stage switch
        {
            LegacyProjectWorkspaceStageV1.Brief =>
                ProjectWorkspaceStage.Brief,
            LegacyProjectWorkspaceStageV1.ScriptDraft =>
                ProjectWorkspaceStage.ScriptDraft,
            LegacyProjectWorkspaceStageV1.ShotDraft =>
                ProjectWorkspaceStage.ShotDraft,
            LegacyProjectWorkspaceStageV1.ImagePromptsReady =>
                ProjectWorkspaceStage.ShotDraft,
            _ => throw Corrupted("schema v1 工作台阶段无效。")
        };

        ProjectWorkspaceDto workspace = new(
            document.Id,
            stage,
            stored.Brief,
            script,
            Array.AsReadOnly(shots),
            Array.Empty<ReferenceAssetPromptDto>(),
            MaxVideoGenerationDurationSeconds: null,
            Array.Empty<SegmentDraftDto>(),
            IsScriptFrozen: stage == ProjectWorkspaceStage.ShotDraft,
            AreReferenceAssetsFrozen:
                stage == ProjectWorkspaceStage.ShotDraft,
            AreShotsFrozen: false,
            WorkspaceRevision: 0);

        return new ProjectDocument
        {
            SchemaVersion = CurrentSchemaVersion,
            Id = document.Id,
            Name = document.Name,
            CreatedAtUtc = document.CreatedAtUtc,
            UpdatedAtUtc = document.UpdatedAtUtc,
            Workspace = FromWorkspace(workspace),
            AgentConversation = new StoredProjectAgentConversationDocument
            {
                NextTurnSequence = 1,
                Turns = []
            }
        };
    }

    private string ResolveReferenceImageAbsolutePath(
        Guid projectId,
        Guid referenceAssetId,
        StoredReferenceImageDocument image)
    {
        string expectedRelative = CreateReferenceImageRelativePath(
            referenceAssetId,
            image.Id,
            GetSupportedExtension(image.RelativePath));

        if (!string.Equals(
                image.RelativePath,
                expectedRelative,
                StringComparison.OrdinalIgnoreCase))
        {
            throw Corrupted("参考图附件路径无效。");
        }

        string projectDirectory = Path.GetFullPath(
            GetProjectDirectoryPath(projectId));
        string absolutePath = Path.GetFullPath(
            Path.Combine(projectDirectory, image.RelativePath));
        string prefix = projectDirectory.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!absolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw Corrupted("参考图附件路径越出项目目录。");
        }

        return absolutePath;
    }

    private static Guid CreateDeterministicLegacyAssetId(
        Guid projectId,
        int sequence)
    {
        Span<byte> input = stackalloc byte[20];
        projectId.TryWriteBytes(input[..16]);
        BinaryPrimitives.WriteInt32LittleEndian(input[16..], sequence);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }

    private static bool AreLegacyPromptsStructurallyValid(
        LegacyStoredShotImagePromptDocumentV2[] prompts)
    {
        for (int index = 0; index < prompts.Length; index++)
        {
            LegacyStoredShotImagePromptDocumentV2? prompt = prompts[index];

            if (prompt is null ||
                prompt.Sequence != index + 1 ||
                prompt.SourceShotSequence <= 0 ||
                !IsSingleLineRequiredText(prompt.Title, 120) ||
                !IsRequiredText(prompt.Prompt, 20_000))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreLegacyPromptsStructurallyValid(
        LegacyStoredImagePromptDocumentV1[] prompts)
    {
        for (int index = 0; index < prompts.Length; index++)
        {
            LegacyStoredImagePromptDocumentV1? prompt = prompts[index];

            if (prompt is null ||
                prompt.Sequence != index + 1 ||
                prompt.SourceShotSequence <= 0 ||
                !IsSingleLineRequiredText(prompt.Title, 120) ||
                !IsRequiredText(prompt.Prompt, 20_000))
            {
                return false;
            }
        }

        return true;
    }

    private static bool LegacyPromptsCoverShots(
        LegacyStoredImagePromptDocumentV1[] prompts,
        int shotCount)
    {
        bool[] covered = new bool[shotCount];

        foreach (LegacyStoredImagePromptDocumentV1 prompt in prompts)
        {
            if (prompt.SourceShotSequence > shotCount)
            {
                return false;
            }

            covered[prompt.SourceShotSequence - 1] = true;
        }

        return covered.All(value => value);
    }

    private static bool IsValidName(string? name)
    {
        return name is not null &&
            name.Length > 0 &&
            name.Length <= ProjectRules.MaxNameLength &&
            !name.Contains('\r') &&
            !name.Contains('\n') &&
            string.Equals(name, name.Trim(), StringComparison.Ordinal);
    }

    private static bool IsLeafFileName(string? fileName)
    {
        return !string.IsNullOrWhiteSpace(fileName) &&
            !fileName.Contains('\0') &&
            string.Equals(
                fileName,
                Path.GetFileName(fileName),
                StringComparison.Ordinal);
    }

    private static bool IsSingleLineRequiredText(string? value, int maxLength)
    {
        return IsRequiredText(value, maxLength) &&
            !value!.Contains('\r') &&
            !value.Contains('\n');
    }

    private static bool IsRequiredText(string? value, int maxLength)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            value.Length <= maxLength &&
            !value.Contains('\0');
    }

    private static string GetSupportedExtension(string path)
    {
        return NormalizeSupportedExtension(Path.GetExtension(path))
            ?? throw Corrupted("参考图附件只支持 PNG、JPG 或 JPEG。");
    }

    private static string? NormalizeSupportedExtension(string? extension)
    {
        string normalized = extension?.ToLowerInvariant() ?? string.Empty;
        return normalized is ".png" or ".jpg" or ".jpeg"
            ? normalized
            : null;
    }

    private void EnsureAvailable()
    {
        if (!StorageInfo.IsAvailable)
        {
            throw new ProjectStorageException(
                ProjectErrorCode.StorageUnavailable,
                StorageInfo.Notice ?? "项目存储当前不可用。");
        }
    }

    private static bool EnsureProjectDirectory(string path)
    {
        bool directoryExisted;

        try
        {
            FileAttributes attributes = File.GetAttributes(path);

            if ((attributes & FileAttributes.Directory) == 0)
            {
                throw new IOException("项目存储路径不是目录。");
            }

            directoryExisted = true;
        }
        catch (FileNotFoundException)
        {
            directoryExisted = false;
        }
        catch (DirectoryNotFoundException)
        {
            directoryExisted = false;
        }

        Directory.CreateDirectory(path);
        return !directoryExisted;
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
        }
    }

    private static void TryDeleteEmptyProjectDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: false);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
        }
    }

    private static ProjectStorageException Corrupted(string message)
    {
        return new ProjectStorageException(
            ProjectErrorCode.StorageCorrupted,
            message);
    }

    private static ProjectStorageException StorageUnavailable(
        string message,
        Exception exception)
    {
        return new ProjectStorageException(
            ProjectErrorCode.StorageUnavailable,
            message,
            exception);
    }

    private enum SchemaDocumentKind
    {
        Current,
        LegacyV5,
        LegacyV4,
        LegacyV3,
        LegacyV2,
        LegacyV1,
        Corrupted,
        Unsupported
    }

    private readonly record struct DocumentReadResult(
        bool Exists,
        ProjectDocument? Document,
        LegacyProjectDocumentV5? LegacyDocumentV5,
        LegacyProjectDocumentV4? LegacyDocumentV4,
        LegacyProjectDocumentV3? LegacyDocumentV3,
        LegacyProjectDocumentV2? LegacyDocumentV2,
        LegacyProjectDocumentV1? LegacyDocumentV1,
        ProjectErrorCode? ErrorCode)
    {
        public static DocumentReadResult Missing =>
            new(false, null, null, null, null, null, null, null);

        public static DocumentReadResult Success(
            ProjectDocument document,
            LegacyProjectDocumentV5? legacyV5 = null,
            LegacyProjectDocumentV4? legacyV4 = null,
            LegacyProjectDocumentV3? legacyV3 = null,
            LegacyProjectDocumentV2? legacyV2 = null,
            LegacyProjectDocumentV1? legacyV1 = null) =>
            new(
                true,
                document,
                legacyV5,
                legacyV4,
                legacyV3,
                legacyV2,
                legacyV1,
                null);

        public static DocumentReadResult Failed(ProjectErrorCode errorCode) =>
            new(true, null, null, null, null, null, null, errorCode);
    }
}

internal sealed record ReferenceImageImportResult(
    bool IsSuccess,
    IReadOnlyList<ReferenceImageAttachmentDto> Images,
    ProjectWorkspaceError? Error)
{
    public static ReferenceImageImportResult Success(
        IReadOnlyList<ReferenceImageAttachmentDto> images) =>
        new(true, images, null);

    public static ReferenceImageImportResult Failure(
        ProjectWorkspaceErrorCode code,
        string message) =>
        new(
            false,
            Array.Empty<ReferenceImageAttachmentDto>(),
            new ProjectWorkspaceError(code, null, message));
}

internal sealed class ProjectReferenceImageStore
{
    private readonly ProjectJsonStore _store;

    internal ProjectReferenceImageStore(ProjectJsonStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    internal async Task<ReferenceImageImportResult> ImportAsync(
        Guid projectId,
        Guid referenceAssetId,
        IReadOnlyList<string> sourceFilePaths,
        CancellationToken cancellationToken)
    {
        List<ReferenceImageAttachmentDto> imported = [];

        try
        {
            foreach (string sourcePath in sourceFilePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SourceImage source;

                try
                {
                    source = await ReadSourceAsync(
                        sourcePath,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (InvalidReferenceImageException exception)
                {
                    DeleteReferenceImagesBestEffort(
                        projectId,
                        referenceAssetId,
                        imported);
                    return ReferenceImageImportResult.Failure(
                        ProjectWorkspaceErrorCode.InvalidReferenceImage,
                        exception.Message);
                }

                Guid imageId = Guid.NewGuid();
                string relativePath =
                    ProjectJsonStore.CreateReferenceImageRelativePath(
                        referenceAssetId,
                        imageId,
                        source.Extension);
                string finalPath = Path.Combine(
                    _store.GetProjectDirectoryPath(projectId),
                    relativePath);
                string destinationDirectory = Path.GetDirectoryName(finalPath)
                    ?? throw new InvalidOperationException(
                        "参考图目标目录无效。");
                string temporaryPath = Path.Combine(
                    destinationDirectory,
                    $".{imageId:N}-{Guid.NewGuid():N}.tmp");

                try
                {
                    Directory.CreateDirectory(destinationDirectory);
                    await using (FileStream destination = new(
                        temporaryPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        bufferSize: 16_384,
                        FileOptions.Asynchronous | FileOptions.SequentialScan |
                            FileOptions.WriteThrough))
                    {
                        await destination.WriteAsync(
                            source.Content,
                            cancellationToken).ConfigureAwait(false);
                        await destination.FlushAsync(cancellationToken)
                            .ConfigureAwait(false);
                        destination.Flush(flushToDisk: true);
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(temporaryPath, finalPath);
                }
                catch (OperationCanceledException)
                {
                    TryDelete(temporaryPath);
                    throw;
                }
                catch (Exception exception)
                    when (ProjectStorageRootResolver.IsStorageException(exception))
                {
                    TryDelete(temporaryPath);
                    DeleteReferenceImagesBestEffort(
                        projectId,
                        referenceAssetId,
                        imported);
                    return ReferenceImageImportResult.Failure(
                        ProjectWorkspaceErrorCode.StorageUnavailable,
                        "无法把参考图安全复制到项目目录。");
                }
                finally
                {
                    TryDelete(temporaryPath);
                }

                imported.Add(new ReferenceImageAttachmentDto(
                    imageId,
                    source.FileName,
                    finalPath,
                    source.Content.LongLength));
            }

            return ReferenceImageImportResult.Success(
                Array.AsReadOnly(imported.ToArray()));
        }
        catch (OperationCanceledException)
        {
            DeleteReferenceImagesBestEffort(
                projectId,
                referenceAssetId,
                imported);
            throw;
        }
    }

    internal void DeleteReferenceImagesBestEffort(
        Guid projectId,
        Guid referenceAssetId,
        IEnumerable<ReferenceImageAttachmentDto> images)
    {
        foreach (ReferenceImageAttachmentDto image in images)
        {
            try
            {
                string relativePath =
                    ProjectJsonStore.CreateReferenceImageRelativePath(
                        referenceAssetId,
                        image.Id,
                        Path.GetExtension(image.LocalPath));
                string path = Path.Combine(
                    _store.GetProjectDirectoryPath(projectId),
                    relativePath);
                File.Delete(path);
            }
            catch (Exception exception)
                when (ProjectStorageRootResolver.IsStorageException(exception) ||
                    exception is ProjectStorageException)
            {
            }
        }
    }

    internal void DeleteReferencesDirectoryBestEffort(Guid projectId)
    {
        try
        {
            string projectDirectory = Path.GetFullPath(
                _store.GetProjectDirectoryPath(projectId));
            string referencesDirectory = Path.GetFullPath(
                _store.GetReferencesDirectoryPath(projectId));
            string expected = Path.Combine(
                projectDirectory,
                "references");

            if (!string.Equals(
                    referencesDirectory,
                    expected,
                    StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Directory.Delete(referencesDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
        }
    }

    private static async Task<SourceImage> ReadSourceAsync(
        string? sourcePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) ||
            sourcePath.Contains('\0') ||
            !Path.IsPathFullyQualified(sourcePath))
        {
            throw new InvalidReferenceImageException(
                "请选择有效的本地 PNG、JPG 或 JPEG 文件。");
        }

        string fullPath;
        string fileName;
        string extension;

        try
        {
            fullPath = Path.GetFullPath(sourcePath);
            fileName = Path.GetFileName(fullPath);
            extension = Path.GetExtension(fullPath).ToLowerInvariant();
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw new InvalidReferenceImageException(
                "参考图文件路径无效。",
                exception);
        }

        if (string.IsNullOrWhiteSpace(fileName) ||
            !string.Equals(
                fileName,
                Path.GetFileName(fileName),
                StringComparison.Ordinal) ||
            extension is not (".png" or ".jpg" or ".jpeg"))
        {
            throw new InvalidReferenceImageException(
                "参考图只支持 PNG、JPG 或 JPEG 文件。");
        }

        byte[] content;

        try
        {
            await using FileStream source = new(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 16_384,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (source.Length <= 0 ||
                source.Length > ReferenceImageRules.MaxImageBytes)
            {
                throw new InvalidReferenceImageException(
                    "单张参考图必须大于 0 字节且不超过 15 MB。");
            }

            content = new byte[(int)source.Length];
            int offset = 0;

            while (offset < content.Length)
            {
                int read = await source.ReadAsync(
                    content.AsMemory(offset),
                    cancellationToken).ConfigureAwait(false);

                if (read == 0)
                {
                    throw new InvalidReferenceImageException(
                        "参考图在读取过程中发生变化或已损坏。");
                }

                offset += read;
            }

            byte[] trailing = new byte[1];
            if (await source.ReadAsync(
                    trailing,
                    cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new InvalidReferenceImageException(
                    "参考图在读取过程中发生变化，请重试。");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidReferenceImageException)
        {
            throw;
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
            throw new InvalidReferenceImageException(
                "无法读取所选参考图文件。",
                exception);
        }

        if (!HasExpectedSignature(extension, content))
        {
            throw new InvalidReferenceImageException(
                "参考图扩展名与实际文件格式不一致。");
        }

        return new SourceImage(fileName, extension, content);
    }

    private static bool HasExpectedSignature(
        string extension,
        byte[] content)
    {
        if (extension == ".png")
        {
            ReadOnlySpan<byte> pngSignature =
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            return content.Length >= pngSignature.Length &&
                content.AsSpan(0, pngSignature.Length)
                    .SequenceEqual(pngSignature);
        }

        return content.Length >= 3 &&
            content[0] == 0xFF &&
            content[1] == 0xD8 &&
            content[2] == 0xFF;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception)
            when (ProjectStorageRootResolver.IsStorageException(exception))
        {
        }
    }

    private sealed record SourceImage(
        string FileName,
        string Extension,
        byte[] Content);

    private sealed class InvalidReferenceImageException : Exception
    {
        public InvalidReferenceImageException(
            string message,
            Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }
}
