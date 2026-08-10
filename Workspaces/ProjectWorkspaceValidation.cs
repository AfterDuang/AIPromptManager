using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace AIPromptManager.Workspaces;

internal static class ProjectWorkspaceValidation
{
    private const int MaxBriefLength = 20_000;
    private const int MaxScriptTitleLength = 120;
    private const int MaxScriptContentLength = 50_000;
    private const int MaxDurationSeconds = 600;
    private const int MaxShotCount = 100;
    private const int MaxTimeRangeLength = 80;
    private const int MaxDescriptionLength = 8_000;
    private const int MaxPromptLength = 20_000;
    private const int MaxReferenceAssetCount = 100;
    private const int MaxReferenceAssetNameLength = 120;
    private const int MaxRevisionRequestLength = 20_000;

    public static ProjectWorkspaceError? ValidateProjectId(Guid projectId)
    {
        return projectId == Guid.Empty
            ? Error(
                ProjectWorkspaceErrorCode.InvalidProjectId,
                nameof(projectId),
                "项目标识无效。")
            : null;
    }

    public static ProjectWorkspaceError? ValidateBrief(
        string? value,
        out string validated)
    {
        validated = value ?? string.Empty;

        if (!IsRequiredText(validated, MaxBriefLength))
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidBrief,
                nameof(GenerateScriptCommand.Brief),
                "创作简报不能为空、包含空字符或超过允许长度。") ;
        }

        return null;
    }

    public static ProjectWorkspaceError? ValidateScript(
        ScriptDraftDto? value,
        out ScriptDraftDto? validated)
    {
        validated = null;

        if (value is null ||
            !IsSingleLineRequiredText(value.Title, MaxScriptTitleLength) ||
            value.DurationSeconds <= 0 ||
            value.DurationSeconds > MaxDurationSeconds ||
            !IsRequiredText(value.Content, MaxScriptContentLength))
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidScript,
                nameof(ScriptDraftDto),
                "剧本标题、时长或正文无效。") ;
        }

        validated = new ScriptDraftDto(
            value.Title,
            value.DurationSeconds,
            value.Content);
        return null;
    }

    public static ProjectWorkspaceError? ValidateShots(
        IReadOnlyList<ShotDraftDto>? values,
        out IReadOnlyList<ShotDraftDto> validated,
        int? expectedDurationSeconds = null)
    {
        validated = Array.Empty<ShotDraftDto>();

        if (values is null || values.Count == 0 || values.Count > MaxShotCount)
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidShots,
                nameof(ShotDraftDto),
                "分镜草稿必须包含有效数量的镜头。") ;
        }

        ShotDraftDto[] copies = new ShotDraftDto[values.Count];
        decimal previousEndSeconds = 0;

        for (int index = 0; index < values.Count; index++)
        {
            ShotDraftDto? value = values[index];

            if (value is null ||
                value.Sequence != index + 1 ||
                !IsSingleLineRequiredText(value.TimeRange, MaxTimeRangeLength) ||
                !TryParseShotTimeRange(
                    value.TimeRange,
                    out decimal startSeconds,
                    out decimal endSeconds) ||
                endSeconds <= startSeconds ||
                (index == 0
                    ? startSeconds != 0
                    : startSeconds != previousEndSeconds) ||
                !IsRequiredText(value.Description, MaxDescriptionLength) ||
                !IsRequiredText(value.Prompt, MaxPromptLength))
            {
                return Error(
                    ProjectWorkspaceErrorCode.InvalidShots,
                    $"{nameof(ShotDraftDto)}[{index}]",
                    "分镜必须按 0-3.5s 形式填写连续且不重叠的时间范围，并包含有效序号、描述和提示词。") ;
            }

            copies[index] = new ShotDraftDto(
                value.Sequence,
                value.TimeRange,
                value.Description,
                value.Prompt);
            previousEndSeconds = endSeconds;
        }

        if (expectedDurationSeconds is int expectedDuration &&
            (expectedDuration <= 0 || previousEndSeconds != expectedDuration))
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidShots,
                nameof(ShotDraftDto.TimeRange),
                "分镜时间范围必须从 0 秒连续覆盖到剧本总时长。") ;
        }

        validated = Array.AsReadOnly(copies);
        return null;
    }

    public static ProjectWorkspaceError?
        ValidateVideoGenerationMaxDuration(
            int? value,
            bool required,
            out int? validated)
    {
        validated = null;

        if (value is null)
        {
            return required
                ? Error(
                    ProjectWorkspaceErrorCode
                        .InvalidVideoGenerationMaxDuration,
                    nameof(ProjectWorkspaceDto
                        .MaxVideoGenerationDurationSeconds),
                    "生成视频前必须设置单段最大时长。")
                : null;
        }

        if (value is < VideoGenerationRules.MinDurationSeconds or
            > VideoGenerationRules.MaxDurationSeconds)
        {
            return Error(
                ProjectWorkspaceErrorCode
                    .InvalidVideoGenerationMaxDuration,
                nameof(ProjectWorkspaceDto
                    .MaxVideoGenerationDurationSeconds),
                "单段最大时长必须是 1 到 600 秒之间的整数。");
        }

        validated = value;
        return null;
    }

    public static ProjectWorkspaceError? ValidateSegments(
        Guid projectId,
        IReadOnlyList<SegmentDraftDto>? values,
        IReadOnlyList<ShotDraftDto> sourceShots,
        IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
        int maxDurationSeconds,
        out IReadOnlyList<SegmentDraftDto> validated)
    {
        validated = Array.Empty<SegmentDraftDto>();

        if (values is null || values.Count == 0)
        {
            return InvalidSegments();
        }

        IReadOnlyList<SegmentDraftDto> expected;

        try
        {
            expected = SegmentPartitioner.Partition(
                projectId,
                sourceShots,
                referenceAssets,
                maxDurationSeconds);
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException)
        {
            return InvalidSegments();
        }

        if (values.Count != expected.Count)
        {
            return InvalidSegments();
        }

        SegmentDraftDto[] copies = new SegmentDraftDto[values.Count];

        for (int index = 0; index < values.Count; index++)
        {
            SegmentDraftDto? value = values[index];
            SegmentDraftDto plan = expected[index];

            if (value is null ||
                !SegmentStructureEquals(value, plan) ||
                value.DurationSeconds <= 0 ||
                value.DurationSeconds > maxDurationSeconds ||
                !IsRequiredText(
                    value.GenerationDescription,
                    MaxDescriptionLength) ||
                !IsRequiredText(
                    value.CameraStylePrompt,
                    MaxPromptLength))
            {
                return InvalidSegments(index);
            }

            copies[index] = CopySegment(value);
        }

        validated = Array.AsReadOnly(copies);
        return null;
    }

    public static ProjectWorkspaceError? ValidateSegmentContent(
        string? generationDescription,
        string? cameraStylePrompt,
        out string validatedGenerationDescription,
        out string validatedCameraStylePrompt)
    {
        validatedGenerationDescription = generationDescription ??
            string.Empty;
        validatedCameraStylePrompt = cameraStylePrompt ?? string.Empty;

        return IsRequiredText(
                validatedGenerationDescription,
                MaxDescriptionLength) &&
            IsRequiredText(validatedCameraStylePrompt, MaxPromptLength)
                ? null
                : InvalidSegments();
    }

    public static ProjectWorkspaceError? ValidateReferenceAssets(
        IReadOnlyList<ReferenceAssetPromptDto>? values,
        IReadOnlyList<ShotDraftDto> sourceShots,
        out IReadOnlyList<ReferenceAssetPromptDto> validated)
    {
        validated = Array.Empty<ReferenceAssetPromptDto>();

        if (values is null ||
            sourceShots is null ||
            values.Count > MaxReferenceAssetCount)
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidReferenceAssets,
                nameof(ReferenceAssetPromptDto),
                "参考图设定数量无效。") ;
        }

        HashSet<int> sourceSequences = [];

        foreach (ShotDraftDto shot in sourceShots)
        {
            sourceSequences.Add(shot.Sequence);
        }

        HashSet<string> identities = new(StringComparer.OrdinalIgnoreCase);
        HashSet<Guid> assetIds = [];
        HashSet<Guid> referenceImageIds = [];
        ReferenceAssetPromptDto[] copies =
            new ReferenceAssetPromptDto[values.Count];

        for (int index = 0; index < values.Count; index++)
        {
            ReferenceAssetPromptDto? value = values[index];

            if (value is null ||
                value.Id == Guid.Empty ||
                !assetIds.Add(value.Id) ||
                value.Sequence != index + 1 ||
                !Enum.IsDefined(value.Kind) ||
                !IsSingleLineRequiredText(
                    value.Name,
                    MaxReferenceAssetNameLength) ||
                !string.Equals(
                    value.Name,
                    value.Name.Trim(),
                    StringComparison.Ordinal) ||
                !IsRequiredText(value.Description, MaxDescriptionLength) ||
                !IsRequiredText(value.Prompt, MaxPromptLength) ||
                value.SourceShotSequences is null)
            {
                return InvalidReferenceAsset(index);
            }

            ProjectWorkspaceError? imageError =
                ValidateReferenceImages(
                    value.ReferenceImages,
                    referenceImageIds,
                    index,
                    out IReadOnlyList<ReferenceImageAttachmentDto>
                        referenceImages);

            if (imageError is not null)
            {
                return imageError;
            }

            string identity = $"{(int)value.Kind}\0{value.Name}";

            if (!identities.Add(identity))
            {
                return Error(
                    ProjectWorkspaceErrorCode.InvalidReferenceAssets,
                    $"{nameof(ReferenceAssetPromptDto)}[{index}]",
                    "同一分类和名称的参考图设定不能重复。") ;
            }

            int[] shotSequenceCopies =
                new int[value.SourceShotSequences.Count];
            int previousSourceSequence = 0;

            for (int sourceIndex = 0;
                sourceIndex < value.SourceShotSequences.Count;
                sourceIndex++)
            {
                int sourceSequence = value.SourceShotSequences[sourceIndex];

                if (!sourceSequences.Contains(sourceSequence) ||
                    (sourceIndex > 0 &&
                     sourceSequence <= previousSourceSequence))
                {
                    return InvalidReferenceAsset(index);
                }

                shotSequenceCopies[sourceIndex] = sourceSequence;
                previousSourceSequence = sourceSequence;
            }

            copies[index] = new ReferenceAssetPromptDto(
                value.Id,
                value.Sequence,
                value.Kind,
                value.Name,
                value.Description,
                Array.AsReadOnly(shotSequenceCopies),
                value.Prompt,
                referenceImages);
        }

        validated = Array.AsReadOnly(copies);
        return null;
    }

    public static ProjectWorkspaceError? ValidateRevisionRequest(
        string? value,
        out string validated)
    {
        validated = value ?? string.Empty;

        if (!IsRequiredText(validated, MaxRevisionRequestLength))
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidRevisionRequest,
                "RevisionRequest",
                "修改要求不能为空、包含空字符或超过允许长度。") ;
        }

        return null;
    }

    public static ProjectWorkspaceError? ValidateAgentInstruction(
        string? value,
        out string validated)
    {
        validated = value ?? string.Empty;
        if (!IsRequiredText(
                validated,
                ProjectAgentConversationRules.MaxInstructionLength))
        {
            return InvalidAgentRequest();
        }

        return null;
    }

    public static ProjectWorkspaceError? ValidateAgentTarget(
        ProjectAgentTargetDto? value,
        out ProjectAgentTargetDto? validated)
    {
        return ValidateAgentTargetCore(value, out validated);
    }

    public static ProjectWorkspaceError? ValidateAgentConversation(
        Guid projectId,
        IReadOnlyList<ProjectAgentTurnDto>? values,
        out IReadOnlyList<ProjectAgentTurnDto> validated)
    {
        validated = Array.Empty<ProjectAgentTurnDto>();

        if (projectId == Guid.Empty ||
            values is null ||
            values.Count > ProjectAgentConversationRules.MaxStoredTurns)
        {
            return InvalidAgentConversationTurn(0);
        }

        HashSet<Guid> turnIds = [];
        HashSet<Guid> proposalIds = [];
        ProjectAgentTurnDto[] copies = new ProjectAgentTurnDto[values.Count];
        long previousSequence = 0;
        long storedTextLength = 0;
        int activeTurnCount = 0;

        for (int index = 0; index < values.Count; index++)
        {
            ProjectAgentTurnDto? value = values[index];

            if (value is null ||
                value.Id == Guid.Empty ||
                !turnIds.Add(value.Id) ||
                value.Sequence <= previousSequence ||
                value.ExpectedWorkspaceRevision < -1 ||
                value.CreatedAtUtc == default ||
                value.UpdatedAtUtc == default ||
                value.CreatedAtUtc.Offset != TimeSpan.Zero ||
                value.UpdatedAtUtc.Offset != TimeSpan.Zero ||
                value.UpdatedAtUtc < value.CreatedAtUtc ||
                !Enum.IsDefined(value.State) ||
                !Enum.IsDefined(value.ContextState) ||
                (value.FailureCode is ProjectWorkspaceErrorCode failureCode &&
                    !Enum.IsDefined(failureCode)))
            {
                return InvalidAgentConversationTurn(index);
            }

            ProjectWorkspaceError? targetError = ValidateAgentTarget(
                value.Target,
                out ProjectAgentTargetDto? target);
            ProjectWorkspaceError? instructionError = ValidateAgentInstruction(
                value.UserInstruction,
                out string instruction);

            if (targetError is not null || instructionError is not null)
            {
                return InvalidAgentConversationTurn(index);
            }

            bool hasSummary = value.AssistantSummary is string summary &&
                IsRequiredText(
                    summary,
                    ProjectAgentConversationRules.MaxAssistantSummaryLength);
            bool hasProposal = value.ProposalId is Guid proposalId &&
                proposalId != Guid.Empty &&
                proposalIds.Add(proposalId);

            if (!AgentTurnShapeIsValid(value, hasSummary, hasProposal))
            {
                return InvalidAgentConversationTurn(index);
            }

            if (value.State is
                ProjectAgentTurnState.Requesting or
                ProjectAgentTurnState.ProposalReady)
            {
                activeTurnCount++;
            }

            storedTextLength += instruction.Length;
            storedTextLength += target!.LabelSnapshot.Length;
            storedTextLength += value.AssistantSummary?.Length ?? 0;

            if (activeTurnCount > 1 ||
                storedTextLength >
                    ProjectAgentConversationRules.MaxStoredTextLength)
            {
                return InvalidAgentConversationTurn(index);
            }

            copies[index] = new ProjectAgentTurnDto(
                value.Id,
                value.Sequence,
                value.ExpectedWorkspaceRevision,
                value.CreatedAtUtc,
                value.UpdatedAtUtc,
                target,
                instruction,
                value.AssistantSummary,
                value.ProposalId,
                value.State,
                value.ContextState,
                value.FailureCode);
            previousSequence = value.Sequence;
        }

        validated = Array.AsReadOnly(copies);
        return null;
    }

    public static ProjectWorkspaceError? ValidateWorkspace(
        ProjectWorkspaceDto? value,
        out ProjectWorkspaceDto? validated)
    {
        return ValidateWorkspaceCore(value, out validated);
    }

    private static ProjectWorkspaceError? ValidateAgentTargetCore(
        ProjectAgentTargetDto? value,
        out ProjectAgentTargetDto? validated)
    {
        validated = null;

        if (value is null ||
            !Enum.IsDefined(value.Kind) ||
            !IsSingleLineRequiredText(
                value.LabelSnapshot,
                ProjectAgentConversationRules.MaxTargetLabelLength) ||
            !string.Equals(
                value.LabelSnapshot,
                value.LabelSnapshot.Trim(),
                StringComparison.Ordinal))
        {
            return InvalidAgentTarget();
        }

        if (!AgentTargetShapeIsValid(value))
        {
            return InvalidAgentTarget();
        }

        validated = new ProjectAgentTargetDto(
            value.Kind,
            value.ShotSequence,
            value.ReferenceAssetId,
            value.LabelSnapshot,
            value.SegmentId);
        return null;
    }

    private static ProjectWorkspaceError? ValidateWorkspaceCore(
        ProjectWorkspaceDto? value,
        out ProjectWorkspaceDto? validated)
    {
        validated = null;

        if (value is null)
        {
            return Error(
                ProjectWorkspaceErrorCode.StorageCorrupted,
                nameof(ProjectWorkspaceDto),
                "项目工作台数据不存在。") ;
        }

        ProjectWorkspaceError? idError = ValidateProjectId(value.ProjectId);

        if (idError is not null ||
            value.WorkspaceRevision < 0 ||
            value.Brief is null ||
            value.Shots is null ||
            value.ReferenceAssets is null ||
            value.Segments is null)
        {
            return idError ?? Error(
                ProjectWorkspaceErrorCode.StorageCorrupted,
                nameof(ProjectWorkspaceDto),
                "项目工作台数据不完整。") ;
        }

        string brief = value.Brief;

        if (brief.Length > MaxBriefLength || brief.Contains('\0'))
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidBrief,
                nameof(ProjectWorkspaceDto.Brief),
                "创作简报包含空字符或超过允许长度。") ;
        }

        ScriptDraftDto? script = null;
        IReadOnlyList<ShotDraftDto> shots = Array.Empty<ShotDraftDto>();
        IReadOnlyList<ReferenceAssetPromptDto> referenceAssets =
            Array.Empty<ReferenceAssetPromptDto>();
        IReadOnlyList<SegmentDraftDto> segments =
            Array.Empty<SegmentDraftDto>();
        ProjectWorkspaceError? maxDurationError =
            ValidateVideoGenerationMaxDuration(
                value.MaxVideoGenerationDurationSeconds,
                value.Stage == ProjectWorkspaceStage.SegmentDraft,
                out int? maxDuration);

        if (maxDurationError is not null)
        {
            return maxDurationError;
        }

        if (value.Stage != ProjectWorkspaceStage.Brief)
        {
            ProjectWorkspaceError? scriptError =
                ValidateScript(value.Script, out script);

            if (scriptError is not null)
            {
                return scriptError;
            }
        }

        if (value.Stage is
            ProjectWorkspaceStage.ShotDraft or
            ProjectWorkspaceStage.SegmentDraft)
        {
            ProjectWorkspaceError? shotsError = ValidateShots(
                value.Shots,
                out shots,
                script!.DurationSeconds);

            if (shotsError is not null)
            {
                return shotsError;
            }
        }

        if (value.Stage is
            ProjectWorkspaceStage.ReferenceAssetsDraft or
            ProjectWorkspaceStage.ShotDraft or
            ProjectWorkspaceStage.SegmentDraft)
        {
            ProjectWorkspaceError? referenceError = ValidateReferenceAssets(
                value.ReferenceAssets,
                shots,
                out referenceAssets);

            if (referenceError is not null)
            {
                return referenceError;
            }
        }

        if (value.Stage == ProjectWorkspaceStage.SegmentDraft)
        {
            ProjectWorkspaceError? segmentError = ValidateSegments(
                value.ProjectId,
                value.Segments,
                shots,
                referenceAssets,
                maxDuration!.Value,
                out segments);

            if (segmentError is not null)
            {
                return segmentError;
            }
        }

        bool shapeIsValid = value.Stage switch
        {
            ProjectWorkspaceStage.Brief =>
                value.Script is null &&
                value.Shots.Count == 0 &&
                value.ReferenceAssets.Count == 0 &&
                value.Segments.Count == 0 &&
                !value.IsScriptFrozen &&
                !value.AreReferenceAssetsFrozen &&
                !value.AreShotsFrozen,
            ProjectWorkspaceStage.ScriptDraft =>
                value.Shots.Count == 0 &&
                value.ReferenceAssets.Count == 0 &&
                value.Segments.Count == 0 &&
                !value.IsScriptFrozen &&
                !value.AreReferenceAssetsFrozen &&
                !value.AreShotsFrozen,
            ProjectWorkspaceStage.ReferenceAssetsDraft =>
                value.Shots.Count == 0 &&
                value.Segments.Count == 0 &&
                value.IsScriptFrozen &&
                !value.AreReferenceAssetsFrozen &&
                !value.AreShotsFrozen,
            ProjectWorkspaceStage.ShotDraft =>
                value.IsScriptFrozen &&
                value.AreReferenceAssetsFrozen &&
                value.Segments.Count == 0 &&
                !value.AreShotsFrozen,
            ProjectWorkspaceStage.SegmentDraft =>
                value.IsScriptFrozen &&
                value.AreReferenceAssetsFrozen &&
                value.AreShotsFrozen &&
                maxDuration is not null,
            _ => false
        };

        if (!shapeIsValid)
        {
            return Error(
                ProjectWorkspaceErrorCode.InvalidStage,
                nameof(ProjectWorkspaceDto.Stage),
                "项目工作台阶段与内容或确认状态不一致。") ;
        }

        validated = new ProjectWorkspaceDto(
            value.ProjectId,
            value.Stage,
            brief,
            script,
            shots,
            referenceAssets,
            maxDuration,
            segments,
            value.IsScriptFrozen,
            value.AreReferenceAssetsFrozen,
            value.AreShotsFrozen,
            value.WorkspaceRevision);
        return null;
    }

    public static bool ScriptEquals(
        ScriptDraftDto left,
        ScriptDraftDto right)
    {
        return left.DurationSeconds == right.DurationSeconds &&
            string.Equals(left.Title, right.Title, StringComparison.Ordinal) &&
            string.Equals(left.Content, right.Content, StringComparison.Ordinal);
    }

    public static bool ShotsEqual(
        IReadOnlyList<ShotDraftDto> left,
        IReadOnlyList<ShotDraftDto> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            ShotDraftDto leftValue = left[index];
            ShotDraftDto rightValue = right[index];

            if (leftValue.Sequence != rightValue.Sequence ||
                !string.Equals(
                    leftValue.TimeRange,
                    rightValue.TimeRange,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    leftValue.Description,
                    rightValue.Description,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    leftValue.Prompt,
                    rightValue.Prompt,
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static bool ReferenceAssetsEqual(
        IReadOnlyList<ReferenceAssetPromptDto> left,
        IReadOnlyList<ReferenceAssetPromptDto> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            ReferenceAssetPromptDto leftValue = left[index];
            ReferenceAssetPromptDto rightValue = right[index];

            if (leftValue.Id != rightValue.Id ||
                leftValue.Sequence != rightValue.Sequence ||
                leftValue.Kind != rightValue.Kind ||
                !string.Equals(
                    leftValue.Name,
                    rightValue.Name,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    leftValue.Description,
                    rightValue.Description,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    leftValue.Prompt,
                    rightValue.Prompt,
                    StringComparison.Ordinal) ||
                !IntListsEqual(
                    leftValue.SourceShotSequences,
                    rightValue.SourceShotSequences) ||
                !ReferenceImagesEqual(
                    leftValue.ReferenceImages,
                    rightValue.ReferenceImages))
            {
                return false;
            }
        }

        return true;
    }

    public static bool SegmentsEqual(
        IReadOnlyList<SegmentDraftDto> left,
        IReadOnlyList<SegmentDraftDto> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            SegmentDraftDto leftValue = left[index];
            SegmentDraftDto rightValue = right[index];

            if (!SegmentStructureEquals(leftValue, rightValue) ||
                !string.Equals(
                    leftValue.GenerationDescription,
                    rightValue.GenerationDescription,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    leftValue.CameraStylePrompt,
                    rightValue.CameraStylePrompt,
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static bool SegmentStructureEquals(
        SegmentDraftDto left,
        SegmentDraftDto right)
    {
        if (left.Id != right.Id ||
            left.Sequence != right.Sequence ||
            left.StartSeconds != right.StartSeconds ||
            left.EndSeconds != right.EndSeconds ||
            left.ShotSlices.Count != right.ShotSlices.Count ||
            left.ReferenceAssetIds.Count != right.ReferenceAssetIds.Count)
        {
            return false;
        }

        for (int index = 0; index < left.ShotSlices.Count; index++)
        {
            SegmentShotSliceDto leftSlice = left.ShotSlices[index];
            SegmentShotSliceDto rightSlice = right.ShotSlices[index];

            if (leftSlice.ShotSequence != rightSlice.ShotSequence ||
                leftSlice.StartSeconds != rightSlice.StartSeconds ||
                leftSlice.EndSeconds != rightSlice.EndSeconds)
            {
                return false;
            }
        }

        for (int index = 0; index < left.ReferenceAssetIds.Count; index++)
        {
            if (left.ReferenceAssetIds[index] !=
                right.ReferenceAssetIds[index])
            {
                return false;
            }
        }

        return true;
    }

    public static bool WorkspaceContentEquals(
        ProjectWorkspaceDto left,
        ProjectWorkspaceDto right)
    {
        bool scriptsEqual = left.Script is null
            ? right.Script is null
            : right.Script is not null &&
                ScriptEquals(left.Script, right.Script);

        return left.ProjectId == right.ProjectId &&
            left.Stage == right.Stage &&
            string.Equals(left.Brief, right.Brief, StringComparison.Ordinal) &&
            scriptsEqual &&
            ShotsEqual(left.Shots, right.Shots) &&
            ReferenceAssetsEqual(
                left.ReferenceAssets,
                right.ReferenceAssets) &&
            left.MaxVideoGenerationDurationSeconds ==
                right.MaxVideoGenerationDurationSeconds &&
            SegmentsEqual(left.Segments, right.Segments) &&
            left.IsScriptFrozen == right.IsScriptFrozen &&
            left.AreReferenceAssetsFrozen ==
                right.AreReferenceAssetsFrozen &&
            left.AreShotsFrozen == right.AreShotsFrozen;
    }

    private static ProjectWorkspaceError? ValidateReferenceImages(
        IReadOnlyList<ReferenceImageAttachmentDto>? values,
        HashSet<Guid> knownIds,
        int assetIndex,
        out IReadOnlyList<ReferenceImageAttachmentDto> validated)
    {
        validated = Array.Empty<ReferenceImageAttachmentDto>();

        if (values is null ||
            values.Count > ReferenceImageRules.MaxImagesPerAsset)
        {
            return InvalidReferenceImage(assetIndex);
        }

        ReferenceImageAttachmentDto[] copies =
            new ReferenceImageAttachmentDto[values.Count];

        for (int index = 0; index < values.Count; index++)
        {
            ReferenceImageAttachmentDto? value = values[index];

            if (value is null ||
                value.Id == Guid.Empty ||
                !knownIds.Add(value.Id) ||
                !IsLeafFileName(value.FileName) ||
                !IsAbsolutePath(value.LocalPath) ||
                value.SizeBytes <= 0 ||
                value.SizeBytes > ReferenceImageRules.MaxImageBytes)
            {
                return InvalidReferenceImage(assetIndex, index);
            }

            copies[index] = new ReferenceImageAttachmentDto(
                value.Id,
                value.FileName,
                value.LocalPath,
                value.SizeBytes);
        }

        validated = Array.AsReadOnly(copies);
        return null;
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
                    StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AgentTurnShapeIsValid(
        ProjectAgentTurnDto value,
        bool hasSummary,
        bool hasProposal)
    {
        return value.State switch
        {
            ProjectAgentTurnState.Requesting =>
                value.AssistantSummary is null &&
                value.ProposalId is null &&
                value.FailureCode is null,
            ProjectAgentTurnState.ProposalReady or
                ProjectAgentTurnState.Applied or
                ProjectAgentTurnState.Discarded =>
                    hasSummary && hasProposal &&
                    value.FailureCode is null,
            ProjectAgentTurnState.Expired =>
                hasSummary && hasProposal &&
                value.FailureCode ==
                    ProjectWorkspaceErrorCode.AgentProposalExpired,
            ProjectAgentTurnState.Failed =>
                value.AssistantSummary is null &&
                value.ProposalId is null &&
                value.FailureCode is not null,
            ProjectAgentTurnState.Stale =>
                ((value.AssistantSummary is null &&
                    value.ProposalId is null) ||
                 (hasSummary && hasProposal)) &&
                value.FailureCode ==
                    ProjectWorkspaceErrorCode.WorkspaceChanged,
            _ => false
        };
    }

    private static bool AgentTargetShapeIsValid(ProjectAgentTargetDto value)
    {
        if (value.Kind is
            ProjectAgentTargetKind.Script or
            ProjectAgentTargetKind.ScriptStage or
            ProjectAgentTargetKind.ReferenceAssetStage or
            ProjectAgentTargetKind.ShotStage or
            ProjectAgentTargetKind.SegmentStage)
        {
            return value.ShotSequence is null &&
                value.ReferenceAssetId is null &&
                value.SegmentId is null;
        }

        if (value.Kind == ProjectAgentTargetKind.Shot)
        {
            return value.ShotSequence is > 0 &&
                value.ReferenceAssetId is null &&
                value.SegmentId is null;
        }

        if (value.Kind == ProjectAgentTargetKind.Segment)
        {
            return value.ShotSequence is null &&
                value.ReferenceAssetId is null &&
                value.SegmentId is Guid segmentId &&
                segmentId != Guid.Empty;
        }

        return value.Kind == ProjectAgentTargetKind.ReferenceAsset &&
            value.ShotSequence is null &&
            value.ReferenceAssetId is Guid id &&
            id != Guid.Empty &&
            value.SegmentId is null;
    }

    private static bool IsLeafFileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Contains('\0') ||
            value is "." or ".." ||
            Path.IsPathRooted(value))
        {
            return false;
        }

        return string.Equals(
            Path.GetFileName(value),
            value,
            StringComparison.Ordinal);
    }

    private static bool IsAbsolutePath(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            !value.Contains('\0') &&
            Path.IsPathFullyQualified(value);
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

    internal static bool TryParseShotTimeRange(
        string value,
        out decimal startSeconds,
        out decimal endSeconds)
    {
        startSeconds = 0;
        endSeconds = 0;

        if (value.Length < 4 ||
            value[^1] != 's' ||
            value.Contains(' ') ||
            value.Contains('\t'))
        {
            return false;
        }

        ReadOnlySpan<char> range = value.AsSpan(0, value.Length - 1);
        int separatorIndex = range.IndexOf('-');

        if (separatorIndex <= 0 ||
            separatorIndex == range.Length - 1 ||
            range[(separatorIndex + 1)..].IndexOf('-') >= 0)
        {
            return false;
        }

        const NumberStyles styles = NumberStyles.AllowDecimalPoint;
        return decimal.TryParse(
                range[..separatorIndex],
                styles,
                CultureInfo.InvariantCulture,
                out startSeconds) &&
            decimal.TryParse(
                range[(separatorIndex + 1)..],
                styles,
                CultureInfo.InvariantCulture,
                out endSeconds);
    }

    private static bool IsRequiredText(string? value, int maxLength)
    {
        return value is not null &&
            value.Length <= maxLength &&
            !string.IsNullOrWhiteSpace(value) &&
            !value.Contains('\0');
    }

    private static bool IsSingleLineRequiredText(
        string? value,
        int maxLength)
    {
        return IsRequiredText(value, maxLength) &&
            !value!.Contains('\r') &&
            !value.Contains('\n');
    }

    private static ProjectWorkspaceError InvalidAgentConversationTurn(
        int index) =>
        Error(
            ProjectWorkspaceErrorCode.StorageCorrupted,
            $"{nameof(ProjectAgentTurnDto)}[{index}]",
            "项目 Agent 对话记录无效。");

    private static ProjectWorkspaceError InvalidAgentTarget() =>
        Error(
            ProjectWorkspaceErrorCode.InvalidAgentTarget,
            "Target",
            "Agent 修订目标无效。");

    private static ProjectWorkspaceError InvalidAgentRequest() =>
        Error(
            ProjectWorkspaceErrorCode.InvalidAgentRequest,
            "Instruction",
            "Agent 修改要求无效。");

    private static ProjectWorkspaceError InvalidReferenceAsset(int index)
    {
        return Error(
            ProjectWorkspaceErrorCode.InvalidReferenceAssets,
            $"{nameof(ReferenceAssetPromptDto)}[{index}]",
            "参考图设定的序号、分类、名称、说明、来源镜头或提示词无效。") ;
    }

    private static ProjectWorkspaceError InvalidReferenceImage(
        int assetIndex,
        int? imageIndex = null)
    {
        return Error(
            ProjectWorkspaceErrorCode.InvalidReferenceImage,
            imageIndex is int index
                ? $"{nameof(ReferenceAssetPromptDto)}[{assetIndex}]." +
                  $"{nameof(ReferenceAssetPromptDto.ReferenceImages)}[{index}]"
                : $"{nameof(ReferenceAssetPromptDto)}[{assetIndex}]." +
                  nameof(ReferenceAssetPromptDto.ReferenceImages),
            "参考图附件标识、文件名、本地路径、大小或数量无效。") ;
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
            Array.AsReadOnly(value.ReferenceAssetIds.ToArray()));
    }

    private static ProjectWorkspaceError InvalidSegments(int? index = null)
    {
        return Error(
            ProjectWorkspaceErrorCode.InvalidSegments,
            index is int segmentIndex
                ? $"{nameof(SegmentDraftDto)}[{segmentIndex}]"
                : nameof(SegmentDraftDto),
            "段落必须连续覆盖完整脚本、符合最大时长，并保留有效的镜头切片、引用与生成文本。");
    }

    private static ProjectWorkspaceError Error(
        ProjectWorkspaceErrorCode code,
        string? fieldName,
        string message)
    {
        return new ProjectWorkspaceError(code, fieldName, message);
    }
}
