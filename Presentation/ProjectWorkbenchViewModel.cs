using AIPromptManager.Projects;
using AIPromptManager.Providers;
using AIPromptManager.Workspaces;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Presentation;

public enum ProjectWorkbenchOperation
{
    None,
    Loading,
    LoadingAgentConversation,
    GeneratingScript,
    CreatingProjectFromScript,
    GeneratingShots,
    GeneratingReferenceAssets,
    ImportingReferenceImages,
    RemovingReferenceImage,
    ReopeningScript,
    ReopeningReferenceAssets,
    PreparingAgentRevision,
    ApplyingAgentRevision,
    DiscardingAgentRevision
}

public enum ProjectDraftSaveState
{
    Saved,
    Pending,
    Saving,
    Invalid,
    Failed
}

public enum ProjectWorkbenchLifecycleTransitionResult
{
    Acquired,
    AgentOperationInProgress,
    TransitionAlreadyPending,
    SaveFailed
}

public enum ProjectAgentPanelServiceState
{
    Unavailable,
    LoadingHistory,
    ReadyUnverified,
    RequestCompleted,
    Requesting,
    ProposalReady,
    ProposalExpired,
    ApplyingProposal,
    DiscardingProposal,
    NotConfigured,
    ConfigurationUnavailable,
    RequestFailed
}

public sealed record WorkbenchExecutionStatus(
    Guid ProviderId,
    string ProviderDisplayName,
    string ModelDisplayName,
    string ModelId,
    string ReasoningDisplayText,
    bool IsProviderDefaultModel,
    ProviderModelVerificationDto Verification);

public sealed class WorkbenchExecutionModelOptionViewModel :
    INotifyPropertyChanged
{
    private ProviderModelVerificationDto _verification;

    public WorkbenchExecutionModelOptionViewModel(
        ProviderProfileDto provider,
        ProviderModelDto model)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(model);

        ProviderId = provider.Id;
        ProviderDisplayName = provider.DisplayName;
        ModelId = model.ModelId;
        ModelDisplayName = string.IsNullOrWhiteSpace(model.DisplayName)
            ? model.ModelId
            : model.DisplayName!.Trim();
        ReasoningCapability = model.ReasoningCapability;
        DefaultThinkingEnabled = model.DefaultThinkingEnabled;
        DefaultReasoningEffort = model.DefaultReasoningEffort;
        IsProviderDefaultModel = string.Equals(
            provider.DefaultModelId,
            model.ModelId,
            StringComparison.Ordinal);
        _verification = model.Verification;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid ProviderId { get; }

    public string ProviderDisplayName { get; }

    public string ModelId { get; }

    public string ModelDisplayName { get; }

    public ModelReasoningCapability ReasoningCapability { get; }

    public bool DefaultThinkingEnabled { get; }

    public ReasoningEffort DefaultReasoningEffort { get; }

    public bool IsProviderDefaultModel { get; }

    public ProviderModelVerificationDto Verification => _verification;

    public string PrimaryText =>
        $"{ProviderDisplayName} / {ModelDisplayName}";

    public string SelectionDescription =>
        $"{(IsProviderDefaultModel ? "默认模型" : "已配置")} · " +
        GetVerificationSummary(Verification);

    public string DetailText =>
        string.Equals(
            ModelDisplayName,
            ModelId,
            StringComparison.Ordinal)
            ? SelectionDescription
            : $"{ModelId} · {SelectionDescription}";

    public string AutomationName => $"{PrimaryText}，{DetailText}";

    internal bool UpdateVerification(
        ProviderModelVerificationDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        if (_verification == verification)
        {
            return false;
        }

        _verification = verification;
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(Verification)));
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(SelectionDescription)));
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(DetailText)));
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(AutomationName)));
        return true;
    }

    private static string GetVerificationSummary(
        ProviderModelVerificationDto verification)
    {
        return verification.Outcome switch
        {
            ProviderVerificationOutcome.Succeeded
                when verification.LatencyMilliseconds is int latency =>
                $"已验证 {latency} ms",
            ProviderVerificationOutcome.Succeeded => "已验证",
            ProviderVerificationOutcome.Unverified => "尚未验证",
            ProviderVerificationOutcome.CredentialsUnavailable => "缺少凭据",
            ProviderVerificationOutcome.AuthenticationFailed => "认证失败",
            ProviderVerificationOutcome.PermissionDenied => "权限不足",
            ProviderVerificationOutcome.EndpointOrModelNotFound =>
                "端点或模型不存在",
            ProviderVerificationOutcome.RateLimitedOrQuotaExceeded =>
                "限流或额度不足",
            ProviderVerificationOutcome.TimedOut => "验证超时",
            ProviderVerificationOutcome.NetworkUnavailable => "网络不可用",
            ProviderVerificationOutcome.InvalidEndpoint => "端点无效",
            ProviderVerificationOutcome.RequestRejected => "请求不兼容",
            ProviderVerificationOutcome.ServiceUnavailable => "服务暂不可用",
            ProviderVerificationOutcome.InvalidSuccessPayload =>
                "响应格式不兼容",
            ProviderVerificationOutcome.ContentBlocked => "验证内容被拦截",
            ProviderVerificationOutcome.RemoteRequestFailed => "验证失败",
            _ => "尚未验证"
        };
    }
}

public sealed class WorkbenchReasoningOptionViewModel
{
    public WorkbenchReasoningOptionViewModel(
        WorkbenchReasoningMode mode,
        string displayName)
    {
        Mode = mode;
        DisplayName = displayName;
    }

    public WorkbenchReasoningMode Mode { get; }

    public string DisplayName { get; }
}

public sealed class ProjectAgentTurnItemViewModel
{
    public ProjectAgentTurnItemViewModel(ProjectAgentTurnDto turn)
    {
        Turn = turn ?? throw new ArgumentNullException(nameof(turn));
    }

    public ProjectAgentTurnDto Turn { get; }

    public long Sequence => Turn.Sequence;

    public string AutomationId =>
        $"Workbench.Agent.History.Turn.{Sequence}";

    public string TargetLabel => Turn.Target.LabelSnapshot;

    public string UserInstruction => Turn.UserInstruction;

    public string AssistantSummary =>
        string.IsNullOrWhiteSpace(Turn.AssistantSummary)
            ? "Agent 未提供可展示的提案摘要。"
            : Turn.AssistantSummary;

    public string CreatedAtText =>
        Turn.CreatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm");

    public string StateText => Turn.State switch
    {
        ProjectAgentTurnState.Requesting => "正在请求",
        ProjectAgentTurnState.ProposalReady => "提案待处理",
        ProjectAgentTurnState.Applied => "已应用",
        ProjectAgentTurnState.Discarded => "暂不修改",
        ProjectAgentTurnState.Expired => "已过期",
        ProjectAgentTurnState.Failed => "请求失败",
        ProjectAgentTurnState.Stale => "工作区已变化",
        _ => "状态未知"
    };

    public string ContextText
    {
        get
        {
            string context = Turn.ContextState ==
                    ProjectAgentContextState.UpstreamInvalidated
                ? "上游内容已变化，此记录仅供回看"
                : string.Empty;

            if (Turn.FailureCode is not ProjectWorkspaceErrorCode failureCode)
            {
                return context;
            }

            string failure = failureCode switch
            {
                ProjectWorkspaceErrorCode.ProviderNotConfigured =>
                    "失败原因：模型服务未配置",
                ProjectWorkspaceErrorCode.ProviderDisabled or
                ProjectWorkspaceErrorCode.ModelNotConfigured or
                ProjectWorkspaceErrorCode.ApiKeyUnavailable =>
                    "失败原因：模型服务配置不可用",
                ProjectWorkspaceErrorCode.RequestTimedOut =>
                    "失败原因：请求超时",
                ProjectWorkspaceErrorCode.RateLimited =>
                    "失败原因：请求受限",
                ProjectWorkspaceErrorCode.WorkspaceChanged =>
                    "失败原因：工作区已变化",
                ProjectWorkspaceErrorCode.AgentRequestInterrupted =>
                    "失败原因：请求被中断",
                ProjectWorkspaceErrorCode.ReasoningOverrideUnsupported =>
                    "失败原因：所选思考强度不受支持",
                _ => "失败原因：Agent 请求未完成"
            };

            return string.IsNullOrEmpty(context)
                ? failure
                : $"{context}；{failure}";
        }
    }

    public string AutomationName =>
        $"{TargetLabel}，{StateText}，{CreatedAtText}";
}

public enum AgentProposalCardChangeKind
{
    Unchanged,
    Modified,
    Added,
    Deleted
}

public sealed class AgentProposalFieldItemViewModel
{
    public AgentProposalFieldItemViewModel(
        string label,
        string value,
        bool isChanged)
    {
        Label = label;
        Value = string.IsNullOrWhiteSpace(value) ? "（空）" : value;
        IsChanged = isChanged;
    }

    public string Label { get; }

    public string Value { get; }

    public bool IsChanged { get; }

    public Visibility HighlightVisibility =>
        IsChanged ? Visibility.Visible : Visibility.Collapsed;

    public string AutomationName =>
        $"{Label}：{Value}{(IsChanged ? "，已变化" : string.Empty)}";
}

public sealed class AgentProposalCardItemViewModel
{
    public AgentProposalCardItemViewModel(
        string automationId,
        string title,
        AgentProposalCardChangeKind changeKind,
        IReadOnlyList<AgentProposalFieldItemViewModel> fields,
        string? impactText = null)
    {
        AutomationId = automationId;
        Title = title;
        ChangeKind = changeKind;
        Fields = fields;
        ImpactText = impactText ?? string.Empty;
    }

    public string AutomationId { get; }

    public string Title { get; }

    public AgentProposalCardChangeKind ChangeKind { get; }

    public IReadOnlyList<AgentProposalFieldItemViewModel> Fields { get; }

    public string ImpactText { get; }

    public string ChangeKindText => ChangeKind switch
    {
        AgentProposalCardChangeKind.Modified => "修改",
        AgentProposalCardChangeKind.Added => "新增",
        AgentProposalCardChangeKind.Deleted => "删除",
        _ => "保留"
    };

    public Visibility ImpactVisibility =>
        string.IsNullOrWhiteSpace(ImpactText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility DeletedVisibility =>
        ChangeKind == AgentProposalCardChangeKind.Deleted
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string AutomationName =>
        $"{Title}，{ChangeKindText}" +
        (string.IsNullOrWhiteSpace(ImpactText)
            ? string.Empty
            : $"，{ImpactText}");
}

public sealed class ShotDraftItemViewModel : INotifyPropertyChanged
{
    private string _timeRange;
    private string _description;
    private string _prompt;
    private bool _isReadOnly;

    public ShotDraftItemViewModel(ShotDraftDto draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        Sequence = draft.Sequence;
        _timeRange = draft.TimeRange;
        _description = draft.Description;
        _prompt = draft.Prompt;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Sequence { get; }

    public string CardTitle => $"镜头 {Sequence:00}";

    public string CardAutomationId => $"Workbench.Shots.Card.{Sequence}";

    public string SelectAutomationId =>
        $"Workbench.Shots.Select.{Sequence}";

    public string TimeRangeAutomationId =>
        $"Workbench.Shots.TimeRange.{Sequence}";

    public string DescriptionAutomationId =>
        $"Workbench.Shots.Description.{Sequence}";

    public string PromptAutomationId =>
        $"Workbench.Shots.Prompt.{Sequence}";

    public string TimeRange
    {
        get => _timeRange;
        set => SetProperty(ref _timeRange, value ?? string.Empty);
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value ?? string.Empty);
    }

    public string Prompt
    {
        get => _prompt;
        set => SetProperty(ref _prompt, value ?? string.Empty);
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set
        {
            if (SetProperty(ref _isReadOnly, value))
            {
                OnPropertyChanged(nameof(IsEditable));
            }
        }
    }

    public bool IsEditable => !IsReadOnly;

    internal ShotDraftDto ToDto()
    {
        return new ShotDraftDto(
            Sequence,
            TimeRange,
            Description,
            Prompt);
    }

    internal void SetReadOnly(bool value)
    {
        IsReadOnly = value;
    }

    private bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class ReferenceImageAttachmentItemViewModel :
    INotifyPropertyChanged
{
    private bool _canRemove;
    private BitmapImage? _previewImage;

    public ReferenceImageAttachmentItemViewModel(
        Guid referenceAssetId,
        ReferenceImageAttachmentDto attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        ReferenceAssetId = referenceAssetId;
        Id = attachment.Id;
        FileName = attachment.FileName;
        LocalPath = attachment.LocalPath;
        SizeBytes = attachment.SizeBytes;
        _ = LoadPreviewAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid ReferenceAssetId { get; }

    public Guid Id { get; }

    public string FileName { get; }

    public string LocalPath { get; }

    public long SizeBytes { get; }

    public BitmapImage? PreviewImage
    {
        get => _previewImage;
        private set
        {
            if (ReferenceEquals(_previewImage, value))
            {
                return;
            }

            _previewImage = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(PreviewImage)));
        }
    }

    public string ImageAutomationId =>
        $"Workbench.ReferenceAssets.Image.{Id:N}";

    public string RemoveAutomationId =>
        $"Workbench.ReferenceAssets.Image.Remove.{Id:N}";

    public string PreviewAutomationId =>
        $"Workbench.ReferenceAssets.Image.Preview.{Id:N}";

    public string PreviewAutomationName => $"预览参考图 {FileName}";

    public string AutomationName => $"参考图 {FileName}";

    public bool CanRemove
    {
        get => _canRemove;
        private set
        {
            if (_canRemove == value)
            {
                return;
            }

            _canRemove = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(CanRemove)));
        }
    }

    internal ReferenceImageAttachmentDto ToDto()
    {
        return new ReferenceImageAttachmentDto(
            Id,
            FileName,
            LocalPath,
            SizeBytes);
    }

    internal void SetCanRemove(bool value)
    {
        CanRemove = value;
    }

    private async Task LoadPreviewAsync()
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(LocalPath);
            using IRandomAccessStreamWithContentType stream =
                await file.OpenReadAsync();
            BitmapImage image = new();
            await image.SetSourceAsync(stream);
            PreviewImage = image;
        }
        catch
        {
            PreviewImage = null;
        }
    }
}

public sealed class ReferenceAssetPromptItemViewModel : INotifyPropertyChanged
{
    private static readonly IReadOnlyList<string> KindDisplayNames =
        new[]
        {
            "角色",
            "服装",
            "道具",
            "地点",
            "载具",
            "生物",
            "图形元素",
            "视觉风格",
            "其他"
        };

    private ReferenceAssetKind _kind;
    private string _name;
    private string _description;
    private string _prompt;
    private bool _isReadOnly;
    private bool _isMediaReadOnly;

    public ReferenceAssetPromptItemViewModel(ReferenceAssetPromptDto prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        Id = prompt.Id;
        Sequence = prompt.Sequence;
        _kind = prompt.Kind;
        _name = prompt.Name;
        _description = prompt.Description;
        SourceShotSequences = prompt.SourceShotSequences.ToArray();
        _prompt = prompt.Prompt;

        foreach (ReferenceImageAttachmentDto attachment in
                 prompt.ReferenceImages)
        {
            ReferenceImages.Add(
                new ReferenceImageAttachmentItemViewModel(Id, attachment));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid Id { get; }

    public int Sequence { get; }

    public IReadOnlyList<string> KindOptions => KindDisplayNames;

    public IReadOnlyList<int> SourceShotSequences { get; }

    public ObservableCollection<ReferenceImageAttachmentItemViewModel>
        ReferenceImages
    {
        get;
    } = new();

    public string CardTitle => $"参考图设定 {Sequence:00}";

    public string SourceShotsText => SourceShotSequences.Count == 0
        ? "未用于任何镜头"
        : $"用于镜头：{string.Join(
            "、",
            SourceShotSequences.Select(value => value.ToString("00")))}";

    public string ImagesCountText =>
        $"{ReferenceImages.Count} / {ReferenceImageRules.MaxImagesPerAsset}";

    public string CardAutomationId =>
        $"Workbench.ReferenceAssets.Card.{Sequence}";

    public string SelectAutomationId =>
        $"Workbench.ReferenceAssets.Select.{Sequence}";

    public string KindAutomationId =>
        $"Workbench.ReferenceAssets.Kind.{Sequence}";

    public string NameAutomationId =>
        $"Workbench.ReferenceAssets.Name.{Sequence}";

    public string DescriptionAutomationId =>
        $"Workbench.ReferenceAssets.Description.{Sequence}";

    public string SourceShotsAutomationId =>
        $"Workbench.ReferenceAssets.SourceShots.{Sequence}";

    public string PromptAutomationId =>
        $"Workbench.ReferenceAssets.Prompt.{Sequence}";

    public string ImagesAddAutomationId =>
        $"Workbench.ReferenceAssets.Images.Add.{Sequence}";

    public string ImagesListAutomationId =>
        $"Workbench.ReferenceAssets.Images.List.{Sequence}";

    public string MediaDropAutomationId =>
        $"Workbench.ReferenceAssets.Images.Drop.{Sequence}";

    public string MediaDropAutomationName =>
        $"{CardTitle}图片区，可拖入 PNG、JPG 或 JPEG 图片";

    public int SelectedKindIndex
    {
        get => (int)_kind;
        set
        {
            if (value < 0 ||
                value >= KindDisplayNames.Count ||
                _kind == (ReferenceAssetKind)value)
            {
                return;
            }

            _kind = (ReferenceAssetKind)value;
            OnPropertyChanged();
        }
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value ?? string.Empty);
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value ?? string.Empty);
    }

    public string Prompt
    {
        get => _prompt;
        set => SetProperty(ref _prompt, value ?? string.Empty);
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        private set
        {
            if (SetProperty(ref _isReadOnly, value))
            {
                OnPropertyChanged(nameof(IsEditable));
            }
        }
    }

    public bool IsEditable => !IsReadOnly;

    public bool IsMediaReadOnly
    {
        get => _isMediaReadOnly;
        private set
        {
            if (SetProperty(ref _isMediaReadOnly, value))
            {
                OnPropertyChanged(nameof(IsMediaEditable));
                OnPropertyChanged(nameof(CanAddImages));
            }
        }
    }

    public bool IsMediaEditable => !IsMediaReadOnly;

    public bool CanAddImages =>
        IsMediaEditable &&
        ReferenceImages.Count < ReferenceImageRules.MaxImagesPerAsset;

    internal ReferenceAssetPromptDto ToDto()
    {
        return new ReferenceAssetPromptDto(
            Id,
            Sequence,
            _kind,
            Name,
            Description,
            SourceShotSequences,
            Prompt,
            ReferenceImages.Select(image => image.ToDto()).ToArray());
    }

    internal void SetReadOnly(bool value, bool mediaReadOnly)
    {
        IsReadOnly = value;
        IsMediaReadOnly = mediaReadOnly;

        foreach (ReferenceImageAttachmentItemViewModel image in
                 ReferenceImages)
        {
            image.SetCanRemove(!mediaReadOnly);
        }
    }

    private bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class ShotReferenceImageOccurrenceViewModel
{
    public ShotReferenceImageOccurrenceViewModel(
        int shotSequence,
        ReferenceAssetPromptItemViewModel asset,
        ReferenceImageAttachmentItemViewModel image)
    {
        ShotSequence = shotSequence;
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        Image = image ?? throw new ArgumentNullException(nameof(image));
    }

    public int ShotSequence { get; }

    public ReferenceAssetPromptItemViewModel Asset { get; }

    public ReferenceImageAttachmentItemViewModel Image { get; }

    public string ImageAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Image.{Image.Id:N}";

    public string RemoveAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Image.Remove.{Image.Id:N}";

    public string AutomationName =>
        $"镜头 {ShotSequence:00} 的{Image.AutomationName}";
}

public sealed class ShotReferenceAssetOccurrenceViewModel
{
    public ShotReferenceAssetOccurrenceViewModel(
        int shotSequence,
        ReferenceAssetPromptItemViewModel asset)
    {
        ShotSequence = shotSequence;
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        ReferenceImages = asset.ReferenceImages
            .Select(image => new ShotReferenceImageOccurrenceViewModel(
                shotSequence,
                asset,
                image))
            .ToArray();
    }

    public int ShotSequence { get; }

    public ReferenceAssetPromptItemViewModel Asset { get; }

    public IReadOnlyList<ShotReferenceImageOccurrenceViewModel>
        ReferenceImages
    {
        get;
    }

    public string CardAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Card";

    public string KindAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Kind";

    public string NameAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Name";

    public string DescriptionAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Description";

    public string SourceShotsAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.SourceShots";

    public string PromptAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Prompt";

    public string ImagesAddAutomationId =>
        $"Workbench.ShotLane.{ShotSequence}.ReferenceAsset." +
        $"{Asset.Id:N}.Images.Add";

    public string AutomationName =>
        $"镜头 {ShotSequence:00} 同步引用{Asset.CardTitle}：{Asset.Name}";
}

public sealed class ShotLaneItemViewModel : INotifyPropertyChanged
{
    private readonly bool _areReferenceAssetsReady;

    public ShotLaneItemViewModel(
        ShotDraftItemViewModel shot,
        bool areReferenceAssetsReady)
    {
        Shot = shot ?? throw new ArgumentNullException(nameof(shot));
        _areReferenceAssetsReady = areReferenceAssetsReady;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ShotDraftItemViewModel Shot { get; }

    public ObservableCollection<ShotReferenceAssetOccurrenceViewModel>
        ReferenceAssetOccurrences
    {
        get;
    } = new();

    public bool IsReferenceAssetsEmpty =>
        ReferenceAssetOccurrences.Count == 0;

    public bool HasReferenceAssets =>
        ReferenceAssetOccurrences.Count > 0;

    public string EmptyAutomationId =>
        $"Workbench.ShotLane.{Shot.Sequence}.ReferenceAssets.Empty";

    public string ReferenceAssetsAutomationId =>
        $"Workbench.Shots.ReferenceAssets.{Shot.Sequence}";

    public string ReferenceAssetsText => !_areReferenceAssetsReady
        ? "关联参考设定：待生成"
        : ReferenceAssetOccurrences.Count == 0
            ? "关联参考设定：无"
            : $"关联参考设定：{string.Join(
                "、",
                ReferenceAssetOccurrences.Select(
                    occurrence => string.IsNullOrWhiteSpace(
                        occurrence.Asset.Name)
                        ? occurrence.Asset.CardTitle
                        : occurrence.Asset.Name.Trim()))}";

    public string AutomationId =>
        $"Workbench.ShotLane.{Shot.Sequence}";

    public string AutomationName =>
        $"镜头 {Shot.Sequence:00} 与其参考图设定";

    internal void NotifyReferenceAssetsTextChanged()
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(ReferenceAssetsText)));
    }
}

public sealed class ProjectWorkbenchViewModel : INotifyPropertyChanged, IDisposable
{
    private enum AgentTargetEligibility
    {
        Unavailable,
        Eligible,
        Locked
    }

    private const int AutosaveDelayMilliseconds = 500;
    private const int MaxScriptDurationSeconds = 600;

    private readonly IProviderSettingsService _providerSettingsService;
    private readonly IProjectWorkspaceService _workspaceService;
    private readonly IProjectAgentConversationService
        _agentConversationService;
    private readonly IProjectService? _projectService;
    private readonly Func<ProjectSummaryDto, CancellationToken, Task>?
        _scratchPromoted;
    private readonly object _loadSync = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private Task<bool>? _loadTask;
    private CancellationTokenSource? _debounceCancellation;
    private Task _debounceTask = Task.CompletedTask;
    private int _operationGate;
    private int _lifecycleTransitionGate;
    private long _editVersion;
    private long _savedVersion;
    private bool _isApplyingWorkspace;
    private bool _autosaveStopped;
    private bool _isDisposed;
    private bool _isLoaded;
    private ProjectWorkspaceStage _stage = ProjectWorkspaceStage.Brief;
    private ProjectWorkbenchOperation _operation;
    private bool _isScriptFrozen;
    private bool _areReferenceAssetsFrozen;
    private string _brief = string.Empty;
    private string _scriptTitle = string.Empty;
    private string _scriptDurationSecondsText = string.Empty;
    private string _scriptContent = string.Empty;
    private ProjectWorkspaceErrorCode? _errorCode;
    private string? _errorMessage;
    private ProjectDraftSaveState _saveState = ProjectDraftSaveState.Saved;
    private string? _saveErrorMessage;
    private ProjectSummaryDto? _project;
    private long _workspaceRevision;
    private ProjectAgentPanelServiceState _agentServiceState =
        ProjectAgentPanelServiceState.Unavailable;
    private ProjectAgentRevisionProposalDto? _activeAgentProposal;
    private string _agentInstruction = string.Empty;
    private ProjectWorkspaceErrorCode? _agentErrorCode;
    private string? _agentErrorMessage;
    private ProjectAgentTargetKind? _selectedAgentTargetKind;
    private int? _selectedShotSequence;
    private Guid? _selectedReferenceAssetId;
    private bool _isExecutionSelectionInitialized;
    private string _executionSelectionMessage = "正在读取模型设置…";
    private WorkbenchExecutionModelOptionViewModel?
        _selectedExecutionModel;
    private WorkbenchReasoningOptionViewModel?
        _selectedExecutionReasoning;
    private WorkbenchExecutionStatus? _currentExecutionStatus;
    private ProviderSettingsSnapshotDto?
        _pendingExecutionVerificationSnapshot;

    public ProjectWorkbenchViewModel(
        IProviderSettingsService providerSettingsService,
        IProjectWorkspaceService workspaceService,
        IProjectAgentConversationService agentConversationService,
        ProjectSummaryDto project)
    {
        _providerSettingsService = providerSettingsService
            ?? throw new ArgumentNullException(
                nameof(providerSettingsService));
        _workspaceService = workspaceService
            ?? throw new ArgumentNullException(nameof(workspaceService));
        _agentConversationService = agentConversationService
            ?? throw new ArgumentNullException(
                nameof(agentConversationService));
        _project = project ?? throw new ArgumentNullException(nameof(project));
    }

    public ProjectWorkbenchViewModel(
        IProviderSettingsService providerSettingsService,
        IProjectService projectService,
        IProjectWorkspaceService workspaceService,
        IProjectAgentConversationService agentConversationService,
        Func<ProjectSummaryDto, CancellationToken, Task> scratchPromoted)
    {
        _providerSettingsService = providerSettingsService
            ?? throw new ArgumentNullException(
                nameof(providerSettingsService));
        _projectService = projectService
            ?? throw new ArgumentNullException(nameof(projectService));
        _workspaceService = workspaceService
            ?? throw new ArgumentNullException(nameof(workspaceService));
        _agentConversationService = agentConversationService
            ?? throw new ArgumentNullException(
                nameof(agentConversationService));
        _scratchPromoted = scratchPromoted
            ?? throw new ArgumentNullException(nameof(scratchPromoted));
        _stage = ProjectWorkspaceStage.ScriptDraft;
        _isLoaded = true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? ExecutionSelectionChanged;

    public ObservableCollection<WorkbenchExecutionModelOptionViewModel>
        ExecutionModels
    {
        get;
    } = new();

    public ObservableCollection<WorkbenchReasoningOptionViewModel>
        ExecutionReasoningOptions
    {
        get;
    } = new();

    public bool IsExecutionSelectionInitialized =>
        _isExecutionSelectionInitialized;

    public bool HasExecutionModels => ExecutionModels.Count > 0;

    public WorkbenchExecutionModelOptionViewModel?
        SelectedExecutionModel
    {
        get => _selectedExecutionModel;
        set
        {
            if (value is not null && !ExecutionModels.Contains(value))
            {
                return;
            }

            if (ReferenceEquals(_selectedExecutionModel, value))
            {
                return;
            }

            _selectedExecutionModel = value;
            OnPropertyChanged();
            RebuildExecutionReasoningOptions();
            ExecutionSelectionMessage = value is null &&
                HasExecutionModels
                    ? "请选择本工作台会话使用的模型。"
                    : string.Empty;
            NotifyExecutionSelectionChanged();
        }
    }

    public WorkbenchReasoningOptionViewModel?
        SelectedExecutionReasoning
    {
        get => _selectedExecutionReasoning;
        set
        {
            if (value is not null &&
                !ExecutionReasoningOptions.Contains(value))
            {
                return;
            }

            if (ReferenceEquals(_selectedExecutionReasoning, value))
            {
                return;
            }

            _selectedExecutionReasoning = value;
            OnPropertyChanged();
            NotifyExecutionSelectionChanged();
        }
    }

    public string ExecutionSelectionMessage
    {
        get => _executionSelectionMessage;
        private set => SetProperty(
            ref _executionSelectionMessage,
            value ?? string.Empty);
    }

    public bool CanOpenExecutionSelector => IsInteractionEnabled;

    public bool CanSelectExecutionModel =>
        CanOpenExecutionSelector && HasExecutionModels;

    public bool CanSelectExecutionReasoning =>
        CanSelectExecutionModel &&
        SelectedExecutionModel?.ReasoningCapability ==
            ModelReasoningCapability.Effort;

    public string ExecutionSelectorSummary =>
        !_isExecutionSelectionInitialized
            ? "正在读取模型…"
            : SelectedExecutionModel?.PrimaryText ?? "选择执行模型";

    public string ExecutionReasoningSummary =>
        SelectedExecutionModel is null
            ? _isExecutionSelectionInitialized
                ? "没有可用选择"
                : "请稍候"
            : $"思考：{GetExecutionReasoningDisplayText(
                SelectedExecutionModel,
                SelectedExecutionReasoning?.Mode ??
                    WorkbenchReasoningMode.Default)}";

    public string ExecutionSelectorAutomationName
    {
        get
        {
            WorkbenchExecutionStatus? status = CurrentExecutionStatus;

            return status is null
                ? $"执行模型选择器，{ExecutionSelectorSummary}。" +
                  ExecutionSelectionMessage
                : $"执行模型选择器，当前 {status.ProviderDisplayName} / " +
                  $"{status.ModelDisplayName}，思考：" +
                  $"{status.ReasoningDisplayText}。打开以切换本工作台会话设置。";
        }
    }

    public string ExecutionSelectorToolTip
    {
        get
        {
            WorkbenchExecutionStatus? status = CurrentExecutionStatus;

            if (status is null)
            {
                return ExecutionSelectionMessage;
            }

            return $"供应商：{status.ProviderDisplayName}\n" +
                $"模型：{status.ModelDisplayName}（{status.ModelId}）\n" +
                $"思考：{status.ReasoningDisplayText}\n" +
                $"{SelectedExecutionModel?.SelectionDescription}\n" +
                "仅作用于当前工作台会话。";
        }
    }

    public string ExecutionReasoningToolTip =>
        SelectedExecutionModel?.ReasoningCapability ==
            ModelReasoningCapability.Effort
            ? "为当前工作台会话选择思考强度；切换模型后恢复为默认。"
            : "所选模型只允许使用保存的默认推理行为。";

    public WorkbenchExecutionStatus? CurrentExecutionStatus =>
        _currentExecutionStatus;

    public ProjectSummaryDto? Project => _project;

    public Guid? ProjectId => _project?.Id;

    public bool IsScratch => _project is null;

    public string ProjectName => _project?.Name ?? "未命名工作台";

    public string AgentPanelTitle => _project is null ? "工作台 Agent" : $"{_project.Name} Agent";

    public long WorkspaceRevision => _workspaceRevision;

    public ProjectAgentPanelServiceState AgentServiceState
    {
        get => _agentServiceState;
        private set
        {
            if (SetProperty(ref _agentServiceState, value))
            {
                OnPropertyChanged(nameof(AgentServiceStatusText));
                OnPropertyChanged(nameof(AgentServiceStatusDetail));
            }
        }
    }

    public string AgentServiceStatusText => AgentServiceState switch
    {
        ProjectAgentPanelServiceState.Unavailable => "待创建项目",
        ProjectAgentPanelServiceState.LoadingHistory => "正在加载历史",
        ProjectAgentPanelServiceState.ReadyUnverified => "尚未验证",
        ProjectAgentPanelServiceState.RequestCompleted => "请求已完成",
        ProjectAgentPanelServiceState.Requesting => "正在请求",
        ProjectAgentPanelServiceState.ProposalReady => "提案待处理",
        ProjectAgentPanelServiceState.ProposalExpired => "提案已过期",
        ProjectAgentPanelServiceState.ApplyingProposal => "正在应用",
        ProjectAgentPanelServiceState.DiscardingProposal => "正在放弃",
        ProjectAgentPanelServiceState.NotConfigured => "未配置",
        ProjectAgentPanelServiceState.ConfigurationUnavailable => "配置不可用",
        ProjectAgentPanelServiceState.RequestFailed => "请求失败",
        _ => "尚未验证"
    };

    public string AgentServiceStatusDetail => AgentServiceState switch
    {
        ProjectAgentPanelServiceState.Unavailable =>
            "创建真实项目后，才能按当前卡片上下文请求 Agent。",
        ProjectAgentPanelServiceState.LoadingHistory =>
            "正在读取此项目已保存的对话与待处理提案。",
        ProjectAgentPanelServiceState.ReadyUnverified =>
            "项目历史已加载；当前实时模型服务状态尚未验证。",
        ProjectAgentPanelServiceState.RequestCompleted =>
            "最近一次请求已完成；这不表示持续连接状态。",
        ProjectAgentPanelServiceState.Requesting =>
            "正在按当前工作区版本准备修改提案。",
        ProjectAgentPanelServiceState.ProposalReady =>
            "Agent 已返回提案；工作区尚未被修改。",
        ProjectAgentPanelServiceState.ProposalExpired =>
            "Agent 提案已超过 30 分钟有效期，不能再应用。",
        ProjectAgentPanelServiceState.ApplyingProposal =>
            "正在校验并应用所选提案。",
        ProjectAgentPanelServiceState.DiscardingProposal =>
            "正在把提案标记为暂不修改。",
        ProjectAgentPanelServiceState.NotConfigured =>
            "服务明确报告尚未配置模型供应商。",
        ProjectAgentPanelServiceState.ConfigurationUnavailable =>
            "已有配置当前不可用于此请求，请检查设置。",
        ProjectAgentPanelServiceState.RequestFailed =>
            "最近一次请求失败；现有卡片没有被提案覆盖。",
        _ => "模型服务状态尚未验证。"
    };

    public ProjectWorkspaceErrorCode? AgentErrorCode => _agentErrorCode;

    public string? AgentErrorMessage
    {
        get => _agentErrorMessage;
        private set
        {
            if (SetProperty(ref _agentErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasAgentPanelError));
            }
        }
    }

    public bool HasAgentPanelError =>
        !string.IsNullOrWhiteSpace(AgentErrorMessage);

    public ProjectAgentTargetKind? SelectedAgentTargetKind =>
        _selectedAgentTargetKind;

    public int? SelectedShotSequence => _selectedShotSequence;

    public Guid? SelectedReferenceAssetId => _selectedReferenceAssetId;

    public bool HasAgentTarget => BuildSelectedAgentTarget() is not null;

    public string AgentTargetLabel =>
        BuildSelectedAgentTarget()?.LabelSnapshot ?? "尚未选择卡片";

    public string AgentTargetDescription
    {
        get
        {
            AgentTargetEligibility eligibility =
                GetSelectedAgentTargetEligibility();

            return (_selectedAgentTargetKind, eligibility) switch
            {
                (ProjectAgentTargetKind.Script,
                    AgentTargetEligibility.Locked) =>
                    "当前剧本已确认，仍保留为 Agent 上下文；重新编辑前不能请求修改。",
                (ProjectAgentTargetKind.Shot,
                    AgentTargetEligibility.Locked) =>
                    "所选分镜已确认，仍保留为 Agent 上下文；重新编辑前不能请求修改。",
                (ProjectAgentTargetKind.Script, _) =>
                    "Agent 将只为当前剧本准备修改提案。",
                (ProjectAgentTargetKind.ScriptStage, _) =>
                    "Agent 将为整个剧本阶段准备修改提案。",
                (ProjectAgentTargetKind.Shot, _) =>
                    "Agent 将只为所选镜头准备修改提案。",
                (ProjectAgentTargetKind.ReferenceAsset, _) =>
                    "Agent 将只为所选参考设定准备修改提案。",
                (ProjectAgentTargetKind.ReferenceAssetStage, _) =>
                    $"Agent 将为参考设定阶段的 {ReferenceAssets.Count} 张卡准备一次完整提案。",
                (ProjectAgentTargetKind.ShotStage, _) =>
                    $"Agent 将为分镜阶段的 {Shots.Count} 张卡准备一次完整提案。",
                _ => "请在画布中选择单张卡片或整个参考设定/分镜阶段。"
            };
        }
    }

    public bool IsSelectedAgentTargetEligible =>
        GetSelectedAgentTargetEligibility() ==
        AgentTargetEligibility.Eligible;

    public bool IsSelectedAgentTargetLocked =>
        GetSelectedAgentTargetEligibility() ==
        AgentTargetEligibility.Locked;

    public bool ShowAgentScriptReopen =>
        IsSelectedAgentTargetLocked &&
        (SelectedAgentTargetKind is ProjectAgentTargetKind.Script or
            ProjectAgentTargetKind.ScriptStage) &&
        ShowScriptReopen;

    public bool ShowAgentReferenceAssetsReopen =>
        IsSelectedAgentTargetLocked &&
        (SelectedAgentTargetKind is ProjectAgentTargetKind.ReferenceAsset or
            ProjectAgentTargetKind.ReferenceAssetStage) &&
        ShowReferenceAssetsReopen;

    public string AgentTargetLockTitle => SelectedAgentTargetKind switch
    {
        ProjectAgentTargetKind.Script => "剧本已锁定",
        ProjectAgentTargetKind.ScriptStage => "剧本阶段已锁定",
        ProjectAgentTargetKind.Shot => "分镜上下文不可用",
        ProjectAgentTargetKind.ReferenceAsset => "参考设定已冻结",
        ProjectAgentTargetKind.ReferenceAssetStage => "参考设定阶段已冻结",
        _ => string.Empty
    };

    public string AgentTargetLockDescription =>
        SelectedAgentTargetKind switch
        {
            ProjectAgentTargetKind.Script or
                ProjectAgentTargetKind.ScriptStage =>
                "剧本已确认并进入下游阶段。当前选择会保留，但必须先重新编辑剧本，才能输入或发送 Agent 修改要求。",
            ProjectAgentTargetKind.Shot =>
                "最终分镜阶段通常保持可编辑；若当前上下文不可用，请返回画布重新选择对应分镜。",
            ProjectAgentTargetKind.ReferenceAsset or
                ProjectAgentTargetKind.ReferenceAssetStage =>
                "参考设定文字已用于生成分镜并被冻结；仍可管理图片，也可先重新编辑参考设定，再请求文字修改。",
            _ => string.Empty
        };

    public string AgentTargetReopenImpactText =>
        SelectedAgentTargetKind switch
        {
            ProjectAgentTargetKind.Script or
                ProjectAgentTargetKind.ScriptStage =>
                "确认后保留剧本、当前选择和未发送文字；清除参考设定及其本地图片副本，并清空分镜。不会自动发送或调用模型。",
            ProjectAgentTargetKind.Shot =>
                "分镜阶段不需要回退即可编辑；重新选择后不会清理剧本、参考设定或图片。",
            ProjectAgentTargetKind.ReferenceAsset or
                ProjectAgentTargetKind.ReferenceAssetStage =>
                "确认后保留剧本、全部参考设定及其图片、当前选择和未发送文字；清空分镜与关联并恢复参考设定文字编辑。不会自动发送或调用模型。",
            _ => string.Empty
        };

    public string AgentInstruction
    {
        get => _agentInstruction;
        set
        {
            if (SetProperty(ref _agentInstruction, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanSendAgentRequest));
            }
        }
    }

    public bool HasAgentConversation =>
        AgentConversationTurns.Count > 0;

    public string AgentConversationStatusText =>
        HasAgentConversation
            ? $"已保存 {AgentConversationTurns.Count} 条项目对话"
            : "此项目还没有 Agent 对话";

    public bool HasActiveAgentProposal =>
        _activeAgentProposal is not null;

    public string AgentProposalSummary =>
        _activeAgentProposal?.Summary ?? string.Empty;

    public string AgentProposalTargetLabel =>
        _activeAgentProposal?.Target.LabelSnapshot ?? string.Empty;

    public bool HasAgentProposalCards => AgentProposalCards.Count > 0;

    public string AgentProposalChangeSummary
    {
        get
        {
            int modified = AgentProposalCards.Count(
                card => card.ChangeKind ==
                    AgentProposalCardChangeKind.Modified);
            int added = AgentProposalCards.Count(
                card => card.ChangeKind == AgentProposalCardChangeKind.Added);
            int deleted = AgentProposalCards.Count(
                card => card.ChangeKind ==
                    AgentProposalCardChangeKind.Deleted);
            int unchanged = AgentProposalCards.Count(
                card => card.ChangeKind ==
                    AgentProposalCardChangeKind.Unchanged);
            return $"修改 {modified} · 新增 {added} · 删除 {deleted} · 保留 {unchanged}";
        }
    }

    public string AgentProposalApplyText =>
        _activeAgentProposal?.Target.Kind is
            ProjectAgentTargetKind.ScriptStage or
            ProjectAgentTargetKind.ReferenceAssetStage or
            ProjectAgentTargetKind.ShotStage
            ? "应用全部修改"
            : "应用修改";

    public string AgentProposalApplyAutomationName =>
        $"{AgentProposalApplyText}，目标 {AgentProposalTargetLabel}";

    public DateTimeOffset? ActiveAgentProposalExpiresAtUtc =>
        _activeAgentProposal?.ExpiresAtUtc;

    public bool IsActiveAgentProposalStale =>
        _activeAgentProposal is not null &&
        _activeAgentProposal.ExpectedWorkspaceRevision != WorkspaceRevision;

    public bool IsActiveAgentProposalExpired =>
        _activeAgentProposal is not null &&
        _activeAgentProposal.ExpiresAtUtc <= DateTimeOffset.UtcNow;

    public string AgentProposalRevisionText =>
        _activeAgentProposal is null
            ? string.Empty
            : $"提案版本 {_activeAgentProposal.ExpectedWorkspaceRevision} · " +
              $"当前版本 {WorkspaceRevision}";

    public string AgentProposalWarningText =>
        IsActiveAgentProposalStale
            ? "工作区已变化，此提案已过期。请先“暂不修改”，再按最新内容重新发送。"
            : IsActiveAgentProposalExpired
                ? "此提案已超过有效期。请先“暂不修改”，再重新发送。"
                : string.Empty;

    public bool CanEditAgentInstruction =>
        !IsScratch &&
        IsSelectedAgentTargetEligible &&
        !HasActiveAgentProposal &&
        IsInteractionEnabled;

    public bool CanSendAgentRequest =>
        SelectedExecutionModel is not null &&
        CanEditAgentInstruction &&
        !string.IsNullOrWhiteSpace(AgentInstruction) &&
        AgentInstruction.Trim().Length <=
            ProjectAgentConversationRules.MaxInstructionLength;

    public bool CanApplyAgentProposal =>
        HasActiveAgentProposal &&
        !IsActiveAgentProposalStale &&
        !IsActiveAgentProposalExpired &&
        IsInteractionEnabled;

    public bool CanDiscardAgentProposal =>
        HasActiveAgentProposal &&
        IsInteractionEnabled;

    public ObservableCollection<ShotDraftItemViewModel> Shots { get; } = new();

    public ObservableCollection<ReferenceAssetPromptItemViewModel> ReferenceAssets
    {
        get;
    } = new();

    public ObservableCollection<ShotLaneItemViewModel> ShotLanes { get; } = new();

    public ObservableCollection<ProjectAgentTurnItemViewModel>
        AgentConversationTurns
    {
        get;
    } = new();

    public ObservableCollection<AgentProposalCardItemViewModel>
        AgentProposalCards
    {
        get;
    } = new();

    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                NotifyWorkspaceStateChanged();
            }
        }
    }

    public ProjectWorkspaceStage Stage
    {
        get => _stage;
        private set
        {
            if (SetProperty(ref _stage, value))
            {
                NotifyWorkspaceStateChanged();
            }
        }
    }

    public ProjectWorkbenchOperation Operation
    {
        get => _operation;
        private set
        {
            if (SetProperty(ref _operation, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(IsInteractionEnabled));
                OnPropertyChanged(nameof(BusyStatusText));
                NotifyActionAvailabilityChanged();
            }
        }
    }

    public bool IsBusy => Operation != ProjectWorkbenchOperation.None;

    public bool IsLifecycleTransitionPending =>
        Volatile.Read(ref _lifecycleTransitionGate) != 0;

    public bool IsInteractionEnabled =>
        _isExecutionSelectionInitialized &&
        !IsBusy &&
        !IsLifecycleTransitionPending;

    public string BusyStatusText => Operation switch
    {
        ProjectWorkbenchOperation.Loading => "正在加载项目工作台…",
        ProjectWorkbenchOperation.LoadingAgentConversation =>
            "正在加载项目 Agent 历史…",
        ProjectWorkbenchOperation.GeneratingScript => "正在生成剧本草稿…",
        ProjectWorkbenchOperation.CreatingProjectFromScript =>
            "正在创建项目并生成参考设定…",
        ProjectWorkbenchOperation.GeneratingShots => "正在拆分分镜…",
        ProjectWorkbenchOperation.GeneratingReferenceAssets =>
            "正在生成参考图设定…",
        ProjectWorkbenchOperation.ImportingReferenceImages =>
            "正在导入参考图片…",
        ProjectWorkbenchOperation.RemovingReferenceImage =>
            "正在移除参考图片…",
        ProjectWorkbenchOperation.ReopeningScript =>
            "正在清除下游并重新打开剧本…",
        ProjectWorkbenchOperation.ReopeningReferenceAssets =>
            "正在清除分镜并重新打开参考设定…",
        ProjectWorkbenchOperation.PreparingAgentRevision =>
            "正在准备 Agent 修改提案…",
        ProjectWorkbenchOperation.ApplyingAgentRevision =>
            "正在应用 Agent 修改提案…",
        ProjectWorkbenchOperation.DiscardingAgentRevision =>
            "正在放弃 Agent 修改提案…",
        _ => string.Empty
    };

    public bool HasScript => Stage is
        ProjectWorkspaceStage.ScriptDraft or
        ProjectWorkspaceStage.ReferenceAssetsDraft or
        ProjectWorkspaceStage.ShotDraft;

    public bool HasShots =>
        Stage == ProjectWorkspaceStage.ShotDraft &&
        Shots.Count > 0;

    public bool HasReferenceAssets =>
        Stage is ProjectWorkspaceStage.ReferenceAssetsDraft or
            ProjectWorkspaceStage.ShotDraft;

    public bool IsReferenceAssetsEmpty =>
        HasReferenceAssets && ReferenceAssets.Count == 0;

    public bool IsInitialStage =>
        IsLoaded &&
        !IsScratch &&
        Stage == ProjectWorkspaceStage.Brief;

    public bool IsScriptFrozen
    {
        get => _isScriptFrozen;
        private set
        {
            if (SetProperty(ref _isScriptFrozen, value))
            {
                NotifyActionAvailabilityChanged();
                OnPropertyChanged(nameof(ScriptStatusText));
            }
        }
    }

    public bool AreReferenceAssetsFrozen
    {
        get => _areReferenceAssetsFrozen;
        private set
        {
            if (SetProperty(ref _areReferenceAssetsFrozen, value))
            {
                NotifyActionAvailabilityChanged();
                OnPropertyChanged(nameof(ReferenceAssetsStatusText));
            }
        }
    }

    public bool IsScriptEditorReadOnly =>
        !IsInteractionEnabled ||
        !HasScript ||
        IsScriptFrozen ||
        Stage != ProjectWorkspaceStage.ScriptDraft;

    public bool AreShotEditorsReadOnly =>
        !IsInteractionEnabled ||
        !HasShots ||
        Stage != ProjectWorkspaceStage.ShotDraft;

    public bool AreReferenceAssetEditorsReadOnly =>
        !IsInteractionEnabled ||
        !HasReferenceAssets ||
        AreReferenceAssetsFrozen ||
        Stage != ProjectWorkspaceStage.ReferenceAssetsDraft;

    public bool AreReferenceAssetMediaEditorsReadOnly =>
        !IsInteractionEnabled ||
        !HasReferenceAssets;

    public bool ShowScriptActions =>
        HasScript &&
        !IsScriptFrozen &&
        Stage == ProjectWorkspaceStage.ScriptDraft;

    public bool ShowShotActions =>
        false;

    public bool ShowReferenceAssetActions =>
        HasReferenceAssets &&
        !AreReferenceAssetsFrozen &&
        Stage == ProjectWorkspaceStage.ReferenceAssetsDraft;

    public bool ShowScriptReopen =>
        !IsScratch &&
        IsScriptFrozen &&
        Stage is ProjectWorkspaceStage.ReferenceAssetsDraft or
            ProjectWorkspaceStage.ShotDraft;

    public bool ShowReferenceAssetsReopen =>
        !IsScratch &&
        AreReferenceAssetsFrozen &&
        Stage == ProjectWorkspaceStage.ShotDraft;

    public bool CanReopenScript =>
        ShowScriptReopen && IsInteractionEnabled;

    public bool CanReopenReferenceAssets =>
        ShowReferenceAssetsReopen && IsInteractionEnabled;

    public string ScriptStatusText => IsScratch
        ? "临时草稿 · 尚未创建项目"
        : IsScriptFrozen
            ? "已确认 · 可重新编辑"
            : "当前草稿 · 可编辑";

    public string ShotsStatusText => HasShots
        ? "当前草稿 · 可编辑"
        : "待确认参考设定后生成";

    public string ReferenceAssetsStatusText => HasReferenceAssets
        ? AreReferenceAssetsFrozen
            ? "已用于生成分镜 · 文字冻结 · 图片仍可管理"
            : "当前草稿 · 可编辑"
        : "待确认剧本后生成";

    public string ConfirmScriptText => IsScratch
        ? "创建项目并生成参考设定"
        : "确认剧本并生成参考设定";

    public string Brief
    {
        get => _brief;
        set
        {
            if (SetProperty(ref _brief, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(CanGenerateScript));
                OnPersistedDraftChanged();
            }
        }
    }

    public string ScriptTitle
    {
        get => _scriptTitle;
        set
        {
            if (SetProperty(ref _scriptTitle, value ?? string.Empty))
            {
                NotifyActionAvailabilityChanged();

                if (SelectedAgentTargetKind ==
                    ProjectAgentTargetKind.Script)
                {
                    OnPropertyChanged(nameof(AgentTargetLabel));
                }

                OnPersistedDraftChanged();
            }
        }
    }

    public string ScriptDurationSecondsText
    {
        get => _scriptDurationSecondsText;
        set
        {
            if (SetProperty(
                    ref _scriptDurationSecondsText,
                    value ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasDurationValidationError));
                NotifyActionAvailabilityChanged();
                OnPersistedDraftChanged();
            }
        }
    }

    public string ScriptContent
    {
        get => _scriptContent;
        set
        {
            if (SetProperty(ref _scriptContent, value ?? string.Empty))
            {
                NotifyActionAvailabilityChanged();
                OnPersistedDraftChanged();
            }
        }
    }

    public bool CanGenerateScript =>
        SelectedExecutionModel is not null &&
        IsInitialStage &&
        IsInteractionEnabled &&
        !string.IsNullOrWhiteSpace(Brief);

    public bool CanGenerateShots =>
        SelectedExecutionModel is not null &&
        ShowReferenceAssetActions &&
        IsInteractionEnabled;

    public bool CanGenerateReferenceAssets =>
        SelectedExecutionModel is not null &&
        ShowScriptActions &&
        IsInteractionEnabled &&
        IsScriptDraftValid;

    public ProjectWorkspaceErrorCode? ErrorCode
    {
        get => _errorCode;
        private set => SetProperty(ref _errorCode, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public ProjectDraftSaveState SaveState
    {
        get => _saveState;
        private set
        {
            if (SetProperty(ref _saveState, value))
            {
                OnPropertyChanged(nameof(IsSavingDraft));
                OnPropertyChanged(nameof(HasSaveError));
                OnPropertyChanged(nameof(SaveStatusText));
            }
        }
    }

    public bool IsSavingDraft => SaveState == ProjectDraftSaveState.Saving;

    public bool HasSaveError =>
        (SaveState == ProjectDraftSaveState.Invalid ||
         SaveState == ProjectDraftSaveState.Failed) &&
        !string.IsNullOrWhiteSpace(SaveErrorMessage);

    public string? SaveErrorMessage
    {
        get => _saveErrorMessage;
        private set
        {
            if (SetProperty(ref _saveErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasSaveError));
            }
        }
    }

    public string SaveStatusText => IsScratch
        ? "临时草稿仅保留在当前窗口"
        : SaveState switch
        {
            ProjectDraftSaveState.Pending => "等待自动保存…",
            ProjectDraftSaveState.Saving => "正在保存到本机…",
            ProjectDraftSaveState.Invalid => "当前内容无效，尚未保存",
            ProjectDraftSaveState.Failed => "保存失败，修改尚未写入本机",
            _ => "已保存到本机"
        };

    public bool HasDurationValidationError =>
        HasScript && !TryParseDuration(out _);

    public bool IsScriptDraftValid =>
        HasScript &&
        !string.IsNullOrWhiteSpace(ScriptTitle) &&
        !string.IsNullOrWhiteSpace(ScriptContent) &&
        !HasDurationValidationError;

    public bool NeedsProviderConfiguration =>
        ErrorCode is
            ProjectWorkspaceErrorCode.ProviderNotConfigured or
            ProjectWorkspaceErrorCode.ProviderDisabled or
            ProjectWorkspaceErrorCode.ModelNotConfigured or
            ProjectWorkspaceErrorCode.ApiKeyUnavailable or
            ProjectWorkspaceErrorCode.UnsupportedProviderProtocol or
            ProjectWorkspaceErrorCode.InvalidProviderEndpoint;

    public string ErrorTitle
    {
        get
        {
            if (NeedsProviderConfiguration)
            {
                return "需要配置模型服务";
            }

            return ErrorCode switch
            {
                ProjectWorkspaceErrorCode.InvalidBrief or
                ProjectWorkspaceErrorCode.InvalidScript or
                ProjectWorkspaceErrorCode.InvalidShots or
                ProjectWorkspaceErrorCode.InvalidReferenceAssets or
                ProjectWorkspaceErrorCode.InvalidReferenceImage =>
                    "请检查当前内容",
                ProjectWorkspaceErrorCode.ReferenceAssetNotFound or
                ProjectWorkspaceErrorCode.ReferenceImageNotFound =>
                    "参考图内容已变化",
                ProjectWorkspaceErrorCode.ReferenceImageLimitExceeded =>
                    "参考图片已达上限",
                ProjectWorkspaceErrorCode.InvalidStage or
                ProjectWorkspaceErrorCode.InvalidReopenTarget or
                ProjectWorkspaceErrorCode.WorkspaceChanged or
                ProjectWorkspaceErrorCode.UpstreamFrozen =>
                    "当前步骤不可用",
                ProjectWorkspaceErrorCode.ReasoningOverrideUnsupported =>
                    "当前思考强度不可用",
                ProjectWorkspaceErrorCode.RequestTimedOut or
                ProjectWorkspaceErrorCode.RateLimited or
                ProjectWorkspaceErrorCode.RemoteRequestFailed or
                ProjectWorkspaceErrorCode.InvalidAgentResponse =>
                    "模型请求未完成",
                ProjectWorkspaceErrorCode.ProviderSettingsUnavailable =>
                    "无法读取模型服务设置",
                ProjectWorkspaceErrorCode.StorageUnavailable or
                ProjectWorkspaceErrorCode.StorageCorrupted or
                ProjectWorkspaceErrorCode.UnsupportedStorageVersion =>
                    "项目保存未完成",
                ProjectWorkspaceErrorCode.InvalidProjectId or
                ProjectWorkspaceErrorCode.ProjectNotFound =>
                    "项目不可用",
                _ => "操作未完成"
            };
        }
    }

    public void SelectScriptAgentTarget()
    {
        if (HasScript)
        {
            SetSelectedAgentTarget(ProjectAgentTargetKind.Script, null, null);
        }
    }

    public void SelectScriptStageAgentTarget()
    {
        if (HasScript)
        {
            SetSelectedAgentTarget(
                ProjectAgentTargetKind.ScriptStage,
                null,
                null);
        }
    }

    public void SelectReferenceAssetStageAgentTarget()
    {
        if (HasReferenceAssets)
        {
            SetSelectedAgentTarget(
                ProjectAgentTargetKind.ReferenceAssetStage,
                null,
                null);
        }
    }

    public void SelectShotStageAgentTarget()
    {
        if (HasShots)
        {
            SetSelectedAgentTarget(
                ProjectAgentTargetKind.ShotStage,
                null,
                null);
        }
    }

    public void SelectShotAgentTarget(int shotSequence)
    {
        if (Shots.Any(shot => shot.Sequence == shotSequence))
        {
            SetSelectedAgentTarget(
                ProjectAgentTargetKind.Shot,
                shotSequence,
                null);
        }
    }

    public void SelectReferenceAssetAgentTarget(Guid referenceAssetId)
    {
        if (ReferenceAssets.Any(asset => asset.Id == referenceAssetId))
        {
            SetSelectedAgentTarget(
                ProjectAgentTargetKind.ReferenceAsset,
                null,
                referenceAssetId);
        }
    }

    public void ClearAgentTarget()
    {
        SetSelectedAgentTarget(null, null, null);
    }

    public bool IsShotAgentTargetSelected(int shotSequence)
    {
        return SelectedAgentTargetKind == ProjectAgentTargetKind.Shot &&
            SelectedShotSequence == shotSequence;
    }

    public bool IsScriptStageAgentTargetSelected =>
        SelectedAgentTargetKind == ProjectAgentTargetKind.ScriptStage;

    public bool IsReferenceAssetStageAgentTargetSelected =>
        SelectedAgentTargetKind ==
            ProjectAgentTargetKind.ReferenceAssetStage;

    public bool IsShotStageAgentTargetSelected =>
        SelectedAgentTargetKind == ProjectAgentTargetKind.ShotStage;

    public bool IsReferenceAssetAgentTargetSelected(Guid referenceAssetId)
    {
        return SelectedAgentTargetKind ==
                ProjectAgentTargetKind.ReferenceAsset &&
            SelectedReferenceAssetId == referenceAssetId;
    }

    public bool IsReferenceAssetRelatedToSelectedShot(Guid referenceAssetId)
    {
        if (SelectedAgentTargetKind != ProjectAgentTargetKind.Shot ||
            SelectedShotSequence is not int shotSequence)
        {
            return false;
        }

        return ReferenceAssets.Any(
            asset => asset.Id == referenceAssetId &&
                asset.SourceShotSequences.Contains(shotSequence));
    }

    public bool IsShotRelatedToSelectedReferenceAsset(int shotSequence)
    {
        if (SelectedAgentTargetKind !=
                ProjectAgentTargetKind.ReferenceAsset ||
            SelectedReferenceAssetId is not Guid referenceAssetId)
        {
            return false;
        }

        return ReferenceAssets.Any(
            asset => asset.Id == referenceAssetId &&
                asset.SourceShotSequences.Contains(shotSequence));
    }

    public void DismissAgentError()
    {
        _agentErrorCode = null;
        AgentErrorMessage = null;
        OnPropertyChanged(nameof(AgentErrorCode));
    }

    public void RefreshAgentProposalExpirationState()
    {
        if (_isDisposed || !IsActiveAgentProposalExpired)
        {
            return;
        }

        OnPropertyChanged(nameof(IsActiveAgentProposalExpired));
        OnPropertyChanged(nameof(AgentProposalWarningText));
        OnPropertyChanged(nameof(CanApplyAgentProposal));

        if (!IsBusy)
        {
            AgentServiceState =
                ProjectAgentPanelServiceState.ProposalExpired;
        }
    }

    public Task<bool> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_loadSync)
        {
            if (_loadTask is { IsCompleted: false })
            {
                return _loadTask;
            }

            if (IsScratch)
            {
                if (IsExecutionSelectionInitialized)
                {
                    return Task.FromResult(true);
                }

                _loadTask =
                    InitializeScratchWorkbenchAsync(cancellationToken);
                return _loadTask;
            }

            if (IsLoaded && IsExecutionSelectionInitialized)
            {
                return Task.FromResult(true);
            }

            _loadTask = LoadCoreAsync(cancellationToken);
            return _loadTask;
        }
    }

    public Task<bool> GenerateScriptAsync(
        CancellationToken cancellationToken = default)
    {
        WorkbenchModelRequestSnapshot? modelRequest =
            CaptureExecutionRequestSnapshot();
        GenerateScriptCommand command = new(
            RequireProjectId(),
            Brief,
            WorkspaceRevision,
            modelRequest);

        return RunWorkspaceOperationAsync(
            ProjectWorkbenchOperation.GeneratingScript,
            token => _workspaceService.GenerateScriptAsync(command, token),
            static () => { },
            cancellationToken);
    }

    public Task<bool> GenerateShotBreakdownAsync(
        CancellationToken cancellationToken = default)
    {
        WorkbenchModelRequestSnapshot? modelRequest =
            CaptureExecutionRequestSnapshot();

        return GenerateShotsForProjectAsync(
            modelRequest,
            cancellationToken);
    }

    public Task<bool> GenerateReferenceAssetsAsync(
        CancellationToken cancellationToken = default)
    {
        WorkbenchModelRequestSnapshot? modelRequest =
            CaptureExecutionRequestSnapshot();
        if (IsScratch)
        {
            return CreateProjectAndGenerateReferenceAssetsAsync(
                modelRequest,
                cancellationToken);
        }

        GenerateReferenceAssetsCommand command = new(
            RequireProjectId(),
            BuildScriptDraft(),
            WorkspaceRevision,
            modelRequest);

        return RunWorkspaceOperationAsync(
            ProjectWorkbenchOperation.GeneratingReferenceAssets,
            token => _workspaceService.GenerateReferenceAssetsAsync(
                command,
                token),
            static () => { },
            cancellationToken);
    }

    public Task<bool> ImportReferenceImagesAsync(
        ReferenceAssetPromptItemViewModel asset,
        IReadOnlyList<string> sourceFilePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(sourceFilePaths);

        ImportReferenceImagesCommand command = new(
            RequireProjectId(),
            asset.Id,
            sourceFilePaths);

        return RunWorkspaceOperationAsync(
            ProjectWorkbenchOperation.ImportingReferenceImages,
            token => _workspaceService.ImportReferenceImagesAsync(
                command,
                token),
            static () => { },
            cancellationToken);
    }

    public Task<bool> RemoveReferenceImageAsync(
        ReferenceAssetPromptItemViewModel asset,
        ReferenceImageAttachmentItemViewModel image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(image);

        RemoveReferenceImageCommand command = new(
            RequireProjectId(),
            asset.Id,
            image.Id);

        return RunWorkspaceOperationAsync(
            ProjectWorkbenchOperation.RemovingReferenceImage,
            token => _workspaceService.RemoveReferenceImageAsync(
                command,
                token),
            static () => { },
            cancellationToken);
    }

    public async Task<bool> PrepareAgentRevisionAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (!CanSendAgentRequest ||
            !TryBeginOperation(
                ProjectWorkbenchOperation.PreparingAgentRevision))
        {
            return false;
        }

        WorkbenchModelRequestSnapshot? modelRequest =
            CaptureExecutionRequestSnapshot();

        try
        {
            DismissAgentError();
            AgentServiceState = ProjectAgentPanelServiceState.Requesting;

            if (!await FlushDraftAsync(cancellationToken))
            {
                SetAgentPanelFailure(
                    SaveErrorMessage ??
                        "请先保存当前编辑，再请求 Agent 修改提案。");
                return false;
            }

            ProjectAgentTargetDto? target = BuildSelectedAgentTarget();

            if (target is null)
            {
                SetAgentPanelFailure("所选卡片已变化，请重新选择后再发送。");
                return false;
            }

            PrepareProjectAgentRevisionResult result =
                await _agentConversationService.PrepareRevisionAsync(
                    new PrepareProjectAgentRevisionCommand(
                        RequireProjectId(),
                        Guid.NewGuid(),
                        WorkspaceRevision,
                        target,
                        AgentInstruction.Trim(),
                        modelRequest),
                    cancellationToken);

            if (!IsValidPrepareAgentResult(result))
            {
                SetAgentPanelFailure(
                    "Agent 服务返回了无效结果，现有卡片未被修改。");
                return false;
            }

            ApplyAgentConversation(result.Conversation, result.Proposal);

            if (!result.IsSuccess)
            {
                SetAgentServiceError(result.Error!);
                return false;
            }

            AgentInstruction = string.Empty;
            AgentServiceState =
                ProjectAgentPanelServiceState.ProposalReady;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetAgentPanelFailure(
                "Agent 请求失败，现有卡片未被修改，请稍后重试。");
            return false;
        }
        finally
        {
            EndOperation();
        }
    }

    public async Task<bool> ApplyAgentProposalAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        ProjectAgentRevisionProposalDto? proposal = _activeAgentProposal;

        if (proposal is null ||
            IsActiveAgentProposalStale ||
            IsActiveAgentProposalExpired ||
            !TryBeginOperation(
                ProjectWorkbenchOperation.ApplyingAgentRevision))
        {
            return false;
        }

        try
        {
            DismissAgentError();
            AgentServiceState =
                ProjectAgentPanelServiceState.ApplyingProposal;

            if (!await FlushDraftAsync(cancellationToken))
            {
                SetAgentPanelFailure(
                    SaveErrorMessage ??
                        "请先保存当前编辑，再应用修改提案。");
                return false;
            }

            if (proposal.ExpectedWorkspaceRevision != WorkspaceRevision)
            {
                NotifyAgentProposalStateChanged();
                SetAgentPanelFailure(
                    "工作区已变化，此提案不能应用。请先暂不修改，再重新发送。",
                    keepProposalState: true);
                return false;
            }

            ApplyProjectAgentRevisionResult result =
                await _agentConversationService.ApplyRevisionAsync(
                    new ApplyProjectAgentRevisionProposalCommand(
                        RequireProjectId(),
                        proposal.ProposalId,
                        WorkspaceRevision),
                    cancellationToken);

            if (!IsValidApplyAgentResult(result))
            {
                SetAgentPanelFailure(
                    "Agent 服务返回了无效结果，现有卡片未被修改。",
                    keepProposalState: true);
                return false;
            }

            if (!result.IsSuccess)
            {
                ApplyAgentConversation(
                    result.Conversation,
                    IsTerminalProposalError(result.Error!.Code)
                        ? null
                        : proposal);
                SetAgentServiceError(result.Error!);
                return false;
            }

            if (!TryApplyWorkspace(result.Workspace))
            {
                SetAgentPanelFailure(
                    "已应用结果不完整；为避免显示错误内容，请重新打开项目。",
                    keepProposalState: true);
                return false;
            }

            ApplyAgentConversation(result.Conversation, null);
            AgentServiceState =
                ProjectAgentPanelServiceState.RequestCompleted;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetAgentPanelFailure(
                "暂时无法应用提案，现有卡片未被修改。",
                keepProposalState: true);
            return false;
        }
        finally
        {
            EndOperation();
        }
    }

    public async Task<bool> DiscardAgentProposalAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        ProjectAgentRevisionProposalDto? proposal = _activeAgentProposal;

        if (proposal is null ||
            !TryBeginOperation(
                ProjectWorkbenchOperation.DiscardingAgentRevision))
        {
            return false;
        }

        try
        {
            DismissAgentError();
            AgentServiceState =
                ProjectAgentPanelServiceState.DiscardingProposal;
            ProjectAgentConversationResult result =
                await _agentConversationService.DiscardRevisionAsync(
                    new DiscardProjectAgentRevisionProposalCommand(
                        RequireProjectId(),
                        proposal.ProposalId),
                    cancellationToken);

            if (!IsValidAgentConversationResult(result))
            {
                SetAgentPanelFailure(
                    "Agent 服务返回了无效结果，提案状态尚未确认。",
                    keepProposalState: true);
                return false;
            }

            ApplyAgentConversation(
                result.Conversation,
                result.ActiveProposal);

            if (!result.IsSuccess)
            {
                SetAgentServiceError(result.Error!);
                return false;
            }

            AgentServiceState =
                ProjectAgentPanelServiceState.RequestCompleted;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetAgentPanelFailure(
                "暂时无法放弃提案，请稍后重试。",
                keepProposalState: true);
            return false;
        }
        finally
        {
            EndOperation();
        }
    }

    public Task<bool> ReopenScriptAsync(
        CancellationToken cancellationToken = default)
    {
        ReopenProjectWorkspaceStageCommand command = new(
            RequireProjectId(),
            ProjectWorkspaceReopenTarget.Script,
            Stage);

        return ReopenStageAndRefreshAgentConversationAsync(
            ProjectWorkbenchOperation.ReopeningScript,
            command,
            cancellationToken);
    }

    public Task<bool> ReopenReferenceAssetsAsync(
        CancellationToken cancellationToken = default)
    {
        ReopenProjectWorkspaceStageCommand command = new(
            RequireProjectId(),
            ProjectWorkspaceReopenTarget.ReferenceAssets,
            Stage);

        return ReopenStageAndRefreshAgentConversationAsync(
            ProjectWorkbenchOperation.ReopeningReferenceAssets,
            command,
            cancellationToken);
    }

    private async Task<bool> ReopenStageAndRefreshAgentConversationAsync(
        ProjectWorkbenchOperation operation,
        ReopenProjectWorkspaceStageCommand command,
        CancellationToken cancellationToken)
    {
        bool reopened = await RunWorkspaceOperationAsync(
            operation,
            token => _workspaceService.ReopenStageAsync(command, token),
            ClearActiveAgentProposalAfterReopen,
            cancellationToken);

        if (!reopened)
        {
            return false;
        }

        await LoadAgentConversationCoreAsync(cancellationToken);
        return true;
    }

    private void ClearActiveAgentProposalAfterReopen()
    {
        _activeAgentProposal = null;
        NotifyAgentProposalStateChanged();
    }

    public async Task<bool> FlushDraftAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        if (!IsLoaded || IsScratch)
        {
            return true;
        }

        CancelPendingDebounce();
        await AwaitDebounceCompletionAsync(cancellationToken);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            long version = _editVersion;

            if (!await SaveLatestDraftAsync(
                    version,
                    force: true,
                    cancellationToken))
            {
                return false;
            }

            if (_savedVersion == _editVersion)
            {
                return true;
            }
        }

        SetSaveFailure(
            "内容仍在变化，暂时无法完成保存。请停止编辑后重试。");
        return false;
    }

    public async Task StopAutosaveAndWaitAsync(
        CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            return;
        }

        _autosaveStopped = true;
        CancelPendingDebounce();
        await AwaitDebounceCompletionAsync(cancellationToken);
        await _saveGate.WaitAsync(cancellationToken);
        _saveGate.Release();
    }

    public ProjectWorkbenchLifecycleTransitionResult
        TryBeginLifecycleTransition()
    {
        ThrowIfDisposed();

        if (Interlocked.CompareExchange(
                ref _lifecycleTransitionGate,
                1,
                0) != 0)
        {
            return ProjectWorkbenchLifecycleTransitionResult
                .TransitionAlreadyPending;
        }

        if (Volatile.Read(ref _operationGate) != 0)
        {
            Interlocked.Exchange(ref _lifecycleTransitionGate, 0);
            return ProjectWorkbenchLifecycleTransitionResult
                .AgentOperationInProgress;
        }

        NotifyLifecycleTransitionStateChanged();
        return ProjectWorkbenchLifecycleTransitionResult.Acquired;
    }

    public void EndLifecycleTransition()
    {
        if (Interlocked.Exchange(
                ref _lifecycleTransitionGate,
                0) == 0 ||
            _isDisposed)
        {
            return;
        }

        NotifyLifecycleTransitionStateChanged();
    }

    public void ReportLifecycleTransitionFailure(string message)
    {
        if (_isDisposed)
        {
            return;
        }

        ErrorCode = null;
        ErrorMessage = message;
        OnPropertyChanged(nameof(NeedsProviderConfiguration));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _autosaveStopped = true;
        CancelPendingDebounce();
        UnsubscribeDraftItems();
        GC.SuppressFinalize(this);
    }

    public void DismissError()
    {
        ErrorCode = null;
        ErrorMessage = null;
        OnPropertyChanged(nameof(NeedsProviderConfiguration));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    private async Task<bool> InitializeScratchWorkbenchAsync(
        CancellationToken cancellationToken)
    {
        await InitializeExecutionSelectionAsync(cancellationToken);
        return true;
    }

    private async Task InitializeExecutionSelectionAsync(
        CancellationToken cancellationToken)
    {
        if (_isExecutionSelectionInitialized)
        {
            return;
        }

        try
        {
            ProviderResult<ProviderSettingsSnapshotDto> result =
                await _providerSettingsService.GetSnapshotAsync(
                    cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (result.IsSuccess && result.Value is not null)
            {
                ApplyExecutionSettingsSnapshot(result.Value);
            }
            else
            {
                ResetExecutionSelection(
                    "暂时无法读取模型设置；当前会话没有可用选择。");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ResetExecutionSelection(
                "暂时无法读取模型设置；当前会话没有可用选择。");
        }

        _isExecutionSelectionInitialized = true;
        if (_pendingExecutionVerificationSnapshot is
            ProviderSettingsSnapshotDto pendingSnapshot)
        {
            _pendingExecutionVerificationSnapshot = null;
            ApplyExecutionVerificationMetadata(pendingSnapshot);
        }

        OnPropertyChanged(nameof(IsExecutionSelectionInitialized));
        OnPropertyChanged(nameof(IsInteractionEnabled));
        NotifyActionAvailabilityChanged();
        NotifyExecutionSelectionChanged();
    }

    private void ApplyExecutionSettingsSnapshot(
        ProviderSettingsSnapshotDto snapshot)
    {
        ResetExecutionSelection(string.Empty);

        foreach (ProviderProfileDto profile in snapshot.Profiles)
        {
            if (!profile.IsEnabled ||
                profile.Protocol != ProviderProtocol.OpenAICompatible)
            {
                continue;
            }

            foreach (ProviderModelDto model in profile.Models)
            {
                if (model is null ||
                    string.IsNullOrWhiteSpace(model.ModelId))
                {
                    continue;
                }

                ExecutionModels.Add(
                    new WorkbenchExecutionModelOptionViewModel(
                        profile,
                        model));
            }
        }

        if (snapshot.DefaultProviderId is Guid defaultProviderId)
        {
            _selectedExecutionModel = ExecutionModels.FirstOrDefault(
                option =>
                    option.ProviderId == defaultProviderId &&
                    option.IsProviderDefaultModel);
        }

        OnPropertyChanged(nameof(HasExecutionModels));
        OnPropertyChanged(nameof(SelectedExecutionModel));
        RebuildExecutionReasoningOptions();

        ExecutionSelectionMessage = ExecutionModels.Count == 0
            ? "没有可用的已启用 OpenAI Compatible 模型。请在设置中配置后重新进入此工作台。"
            : _selectedExecutionModel is null
                ? "当前默认模型不可用于工作台，请从列表中选择本会话模型。"
                : string.Empty;
    }

    public void RefreshExecutionVerificationMetadata(
        ProviderSettingsSnapshotDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!_isExecutionSelectionInitialized)
        {
            _pendingExecutionVerificationSnapshot = snapshot;
            return;
        }

        if (ApplyExecutionVerificationMetadata(snapshot))
        {
            NotifyExecutionSelectionChanged();
        }
    }

    private bool ApplyExecutionVerificationMetadata(
        ProviderSettingsSnapshotDto snapshot)
    {
        bool selectedVerificationChanged = false;

        foreach (WorkbenchExecutionModelOptionViewModel option in
                 ExecutionModels)
        {
            ProviderProfileDto? profile = snapshot.Profiles.FirstOrDefault(
                candidate => candidate.Id == option.ProviderId);
            ProviderModelDto? model = profile?.Models.FirstOrDefault(
                candidate =>
                    string.Equals(
                        candidate.ModelId,
                        option.ModelId,
                        StringComparison.Ordinal));

            if (model is null ||
                !option.UpdateVerification(model.Verification))
            {
                continue;
            }

            if (ReferenceEquals(option, _selectedExecutionModel))
            {
                selectedVerificationChanged = true;
            }
        }

        return selectedVerificationChanged;
    }

    private void ResetExecutionSelection(string message)
    {
        ExecutionModels.Clear();
        ExecutionReasoningOptions.Clear();
        _selectedExecutionModel = null;
        _selectedExecutionReasoning = null;
        _currentExecutionStatus = null;
        ExecutionSelectionMessage = message;
        OnPropertyChanged(nameof(HasExecutionModels));
        OnPropertyChanged(nameof(SelectedExecutionModel));
        OnPropertyChanged(nameof(SelectedExecutionReasoning));
    }

    private void RebuildExecutionReasoningOptions()
    {
        ExecutionReasoningOptions.Clear();

        if (_selectedExecutionModel is null)
        {
            _selectedExecutionReasoning = null;
            OnPropertyChanged(nameof(SelectedExecutionReasoning));
            OnPropertyChanged(nameof(CanSelectExecutionReasoning));
            return;
        }

        ExecutionReasoningOptions.Add(
            new WorkbenchReasoningOptionViewModel(
                WorkbenchReasoningMode.Default,
                "默认"));

        if (_selectedExecutionModel.ReasoningCapability ==
            ModelReasoningCapability.Effort)
        {
            ExecutionReasoningOptions.Add(
                new WorkbenchReasoningOptionViewModel(
                    WorkbenchReasoningMode.Low,
                    "低"));
            ExecutionReasoningOptions.Add(
                new WorkbenchReasoningOptionViewModel(
                    WorkbenchReasoningMode.Medium,
                    "中"));
            ExecutionReasoningOptions.Add(
                new WorkbenchReasoningOptionViewModel(
                    WorkbenchReasoningMode.High,
                    "高"));
            ExecutionReasoningOptions.Add(
                new WorkbenchReasoningOptionViewModel(
                    WorkbenchReasoningMode.XHigh,
                    "极高"));
        }

        _selectedExecutionReasoning = ExecutionReasoningOptions[0];
        OnPropertyChanged(nameof(SelectedExecutionReasoning));
        OnPropertyChanged(nameof(CanSelectExecutionReasoning));
    }

    private WorkbenchModelRequestSnapshot?
        CaptureExecutionRequestSnapshot()
    {
        WorkbenchExecutionModelOptionViewModel? model =
            _selectedExecutionModel;

        return model is null
            ? null
            : new WorkbenchModelRequestSnapshot(
                model.ProviderId,
                model.ModelId,
                _selectedExecutionReasoning?.Mode ??
                    WorkbenchReasoningMode.Default);
    }

    private void NotifyExecutionSelectionChanged()
    {
        WorkbenchExecutionModelOptionViewModel? model =
            _selectedExecutionModel;
        WorkbenchReasoningMode reasoningMode =
            _selectedExecutionReasoning?.Mode ??
                WorkbenchReasoningMode.Default;

        _currentExecutionStatus = model is null
            ? null
            : new WorkbenchExecutionStatus(
                model.ProviderId,
                model.ProviderDisplayName,
                model.ModelDisplayName,
                model.ModelId,
                GetExecutionReasoningDisplayText(
                    model,
                    reasoningMode),
                model.IsProviderDefaultModel,
                model.Verification);

        OnPropertyChanged(nameof(CurrentExecutionStatus));
        OnPropertyChanged(nameof(ExecutionSelectorSummary));
        OnPropertyChanged(nameof(ExecutionReasoningSummary));
        OnPropertyChanged(nameof(ExecutionSelectorAutomationName));
        OnPropertyChanged(nameof(ExecutionSelectorToolTip));
        OnPropertyChanged(nameof(ExecutionReasoningToolTip));
        OnPropertyChanged(nameof(CanSelectExecutionModel));
        OnPropertyChanged(nameof(CanSelectExecutionReasoning));
        NotifyActionAvailabilityChanged();
        ExecutionSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string GetExecutionReasoningDisplayText(
        WorkbenchExecutionModelOptionViewModel model,
        WorkbenchReasoningMode mode)
    {
        if (mode != WorkbenchReasoningMode.Default)
        {
            return mode switch
            {
                WorkbenchReasoningMode.Low => "低",
                WorkbenchReasoningMode.Medium => "中",
                WorkbenchReasoningMode.High => "高",
                WorkbenchReasoningMode.XHigh => "极高",
                _ => "默认"
            };
        }

        return model.ReasoningCapability switch
        {
            ModelReasoningCapability.Effort
                when !model.DefaultThinkingEnabled =>
                "默认（关闭）",
            ModelReasoningCapability.Effort =>
                $"默认（{GetReasoningEffortDisplayText(
                    model.DefaultReasoningEffort)}）",
            ModelReasoningCapability.Toggle =>
                model.DefaultThinkingEnabled
                    ? "默认（开启）"
                    : "默认（关闭）",
            ModelReasoningCapability.Inherit =>
                "默认（供应商默认）",
            _ => "默认"
        };
    }

    private static string GetReasoningEffortDisplayText(
        ReasoningEffort effort)
    {
        return effort switch
        {
            ReasoningEffort.Minimal => "最小",
            ReasoningEffort.Low => "低",
            ReasoningEffort.Medium => "中",
            ReasoningEffort.High => "高",
            ReasoningEffort.XHigh => "极高",
            ReasoningEffort.Max => "最大",
            _ => "供应商默认"
        };
    }

    private async Task<bool> LoadCoreAsync(
        CancellationToken cancellationToken)
    {
        await InitializeExecutionSelectionAsync(cancellationToken);

        bool loaded = await RunWorkspaceOperationAsync(
            ProjectWorkbenchOperation.Loading,
            token => _workspaceService.GetWorkspaceAsync(
                RequireProjectId(),
                token),
            () => IsLoaded = true,
            cancellationToken);

        if (loaded)
        {
            await LoadAgentConversationCoreAsync(cancellationToken);
        }

        return loaded;
    }

    private Task<bool> GenerateShotsForProjectAsync(
        WorkbenchModelRequestSnapshot? modelRequest,
        CancellationToken cancellationToken)
    {
        GenerateShotBreakdownCommand command = new(
            RequireProjectId(),
            BuildScriptDraft(),
            BuildReferenceAssetDraft(),
            WorkspaceRevision,
            modelRequest);

        return RunWorkspaceOperationAsync(
            ProjectWorkbenchOperation.GeneratingShots,
            token => _workspaceService.GenerateShotBreakdownAsync(
                command,
                token),
            static () => { },
            cancellationToken);
    }

    private async Task<bool> CreateProjectAndGenerateReferenceAssetsAsync(
        WorkbenchModelRequestSnapshot? modelRequest,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        if (!IsScratch)
        {
            return await GenerateReferenceAssetsAsync(cancellationToken);
        }

        if (!IsScriptDraftValid ||
            !TryBeginOperation(
                ProjectWorkbenchOperation.CreatingProjectFromScript))
        {
            return false;
        }

        try
        {
            ScriptDraftDto script = BuildScriptDraft();
            ProjectResult<ProjectSummaryDto> creation =
                await _projectService!.CreateProjectFromScriptAsync(
                    new CreateProjectFromScriptCommand(script),
                    cancellationToken);

            if (!IsValidProjectResult(creation))
            {
                SetUnexpectedError();
                return false;
            }

            if (!creation.IsSuccess)
            {
                SetProjectCreationError(creation.Error!);
                return false;
            }

            ProjectSummaryDto project = creation.Value!;
            PromoteScratch(project);
            await _scratchPromoted!(project, cancellationToken);

            ProjectWorkspaceResult createdWorkspace =
                await _workspaceService.GetWorkspaceAsync(
                    project.Id,
                    cancellationToken);

            if (!IsValidResult(createdWorkspace) ||
                !createdWorkspace.IsSuccess ||
                !TryApplyWorkspace(createdWorkspace.Workspace))
            {
                SetServiceError(
                    createdWorkspace.Error ??
                    new ProjectWorkspaceError(
                        ProjectWorkspaceErrorCode.StorageUnavailable,
                        null,
                        "The created workspace could not be loaded."));
                return false;
            }

            ProjectWorkspaceResult result = await _workspaceService
                .GenerateReferenceAssetsAsync(
                    new GenerateReferenceAssetsCommand(
                        project.Id,
                        script,
                        WorkspaceRevision,
                        modelRequest),
                    cancellationToken);

            if (!IsValidResult(result))
            {
                SetUnexpectedError();
                return false;
            }

            if (!result.IsSuccess)
            {
                SetServiceError(result.Error!);
                return false;
            }

            if (!TryApplyWorkspace(result.Workspace))
            {
                SetServiceError(
                    new ProjectWorkspaceError(
                        ProjectWorkspaceErrorCode.InvalidAgentResponse,
                        null,
                        "The workspace response was incomplete."));
                return false;
            }

            await LoadAgentConversationCoreAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetUnexpectedError();
            return false;
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task LoadAgentConversationCoreAsync(
        CancellationToken cancellationToken)
    {
        if (IsScratch)
        {
            AgentServiceState =
                ProjectAgentPanelServiceState.Unavailable;
            return;
        }

        try
        {
            DismissAgentError();
            AgentServiceState =
                ProjectAgentPanelServiceState.LoadingHistory;
            ProjectAgentConversationResult result =
                await _agentConversationService.GetConversationAsync(
                    RequireProjectId(),
                    cancellationToken);

            if (!IsValidAgentConversationResult(result))
            {
                SetAgentPanelFailure(
                    "无法确认项目 Agent 历史；工作台内容仍可继续编辑。");
                return;
            }

            ApplyAgentConversation(
                result.Conversation,
                result.ActiveProposal);

            if (!result.IsSuccess)
            {
                SetAgentServiceError(result.Error!);
                return;
            }

            AgentServiceState = !HasActiveAgentProposal
                ? ProjectAgentPanelServiceState.ReadyUnverified
                : IsActiveAgentProposalExpired
                    ? ProjectAgentPanelServiceState.ProposalExpired
                    : ProjectAgentPanelServiceState.ProposalReady;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetAgentPanelFailure(
                "无法加载项目 Agent 历史；工作台内容仍可继续编辑。");
        }
    }

    private async Task<bool> RunWorkspaceOperationAsync(
        ProjectWorkbenchOperation operation,
        Func<CancellationToken, Task<ProjectWorkspaceResult>> action,
        Action onSuccess,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        if (!TryBeginOperation(operation))
        {
            return false;
        }

        try
        {
            if (operation != ProjectWorkbenchOperation.Loading &&
                !await FlushDraftAsync(cancellationToken))
            {
                return false;
            }

            ProjectWorkspaceResult result = await action(cancellationToken);

            if (!IsValidResult(result))
            {
                SetUnexpectedError();
                return false;
            }

            if (!result.IsSuccess)
            {
                SetServiceError(result.Error!);
                return false;
            }

            if (!TryApplyWorkspace(result.Workspace))
            {
                SetServiceError(
                    new ProjectWorkspaceError(
                        ProjectWorkspaceErrorCode.InvalidAgentResponse,
                        null,
                        "The workspace response was incomplete."));
                return false;
            }

            onSuccess();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetUnexpectedError();
            return false;
        }
        finally
        {
            EndOperation();
        }
    }

    private bool TryBeginOperation(ProjectWorkbenchOperation operation)
    {
        if (Volatile.Read(ref _lifecycleTransitionGate) != 0)
        {
            return false;
        }

        if (Interlocked.CompareExchange(
                ref _operationGate,
                1,
                0) != 0)
        {
            return false;
        }

        if (Volatile.Read(ref _lifecycleTransitionGate) != 0)
        {
            Interlocked.Exchange(ref _operationGate, 0);
            return false;
        }

        Operation = operation;
        DismissError();
        return true;
    }

    private void EndOperation()
    {
        Operation = ProjectWorkbenchOperation.None;
        Interlocked.Exchange(ref _operationGate, 0);
        RefreshAgentProposalExpirationState();
    }

    private void PromoteScratch(ProjectSummaryDto project)
    {
        _project = project;
        _editVersion = 0;
        _savedVersion = 0;
        SaveErrorMessage = null;
        SaveState = ProjectDraftSaveState.Saved;
        OnPropertyChanged(nameof(Project));
        OnPropertyChanged(nameof(ProjectId));
        OnPropertyChanged(nameof(IsScratch));
        OnPropertyChanged(nameof(ProjectName));
        OnPropertyChanged(nameof(AgentPanelTitle));
        OnPropertyChanged(nameof(SaveStatusText));
        RefreshSelectedAgentTarget();
        NotifyWorkspaceStateChanged();
    }

    private bool TryApplyWorkspace(ProjectWorkspaceDto workspace)
    {
        if (!IsValidWorkspace(workspace))
        {
            return false;
        }

        _isApplyingWorkspace = true;

        try
        {
            _brief = workspace.Brief;
            OnPropertyChanged(nameof(Brief));

            ScriptDraftDto? script = workspace.Script;

            _scriptTitle = script?.Title ?? string.Empty;
            _scriptDurationSecondsText =
                script?.DurationSeconds.ToString() ?? string.Empty;
            _scriptContent = script?.Content ?? string.Empty;
            OnPropertyChanged(nameof(ScriptTitle));
            OnPropertyChanged(nameof(ScriptDurationSecondsText));
            OnPropertyChanged(nameof(ScriptContent));

            UnsubscribeDraftItems();
            Shots.Clear();

            foreach (ShotDraftDto shot in workspace.Shots)
            {
                ShotDraftItemViewModel item = new(shot);

                item.PropertyChanged += Shot_PropertyChanged;
                Shots.Add(item);
            }

            ReferenceAssets.Clear();

            foreach (ReferenceAssetPromptDto prompt in workspace.ReferenceAssets)
            {
                ReferenceAssetPromptItemViewModel item = new(prompt);

                item.PropertyChanged += ReferenceAsset_PropertyChanged;
                ReferenceAssets.Add(item);
            }

            RebuildShotLanes(
                workspace.Stage == ProjectWorkspaceStage.ShotDraft);
            _isScriptFrozen = workspace.IsScriptFrozen;
            _areReferenceAssetsFrozen =
                workspace.AreReferenceAssetsFrozen;
            _stage = workspace.Stage;
            _workspaceRevision = workspace.WorkspaceRevision;
            _editVersion = 0;
            _savedVersion = 0;
            SaveErrorMessage = null;
            SaveState = ProjectDraftSaveState.Saved;
            OnPropertyChanged(nameof(IsScriptFrozen));
            OnPropertyChanged(nameof(AreReferenceAssetsFrozen));
            OnPropertyChanged(nameof(Stage));
            OnPropertyChanged(nameof(WorkspaceRevision));
            OnPropertyChanged(nameof(HasDurationValidationError));
            OnPropertyChanged(nameof(IsScriptDraftValid));
            RefreshSelectedAgentTarget();
            NotifyAgentProposalStateChanged();
            NotifyWorkspaceStateChanged();
            return true;
        }
        finally
        {
            _isApplyingWorkspace = false;
        }
    }

    private void RebuildShotLanes(bool areReferenceAssetsReady)
    {
        ShotLanes.Clear();

        foreach (ShotDraftItemViewModel shot in Shots.OrderBy(
                     shot => shot.Sequence))
        {
            ShotLaneItemViewModel lane = new(
                shot,
                areReferenceAssetsReady);

            foreach (ReferenceAssetPromptItemViewModel asset in
                     ReferenceAssets
                         .Where(asset => asset.SourceShotSequences.Contains(
                             shot.Sequence))
                         .OrderBy(asset => asset.Sequence))
            {
                lane.ReferenceAssetOccurrences.Add(
                    new ShotReferenceAssetOccurrenceViewModel(
                        shot.Sequence,
                        asset));
            }

            ShotLanes.Add(lane);
        }
    }

    private void SetSelectedAgentTarget(
        ProjectAgentTargetKind? kind,
        int? shotSequence,
        Guid? referenceAssetId)
    {
        if (_selectedAgentTargetKind == kind &&
            _selectedShotSequence == shotSequence &&
            _selectedReferenceAssetId == referenceAssetId)
        {
            return;
        }

        _selectedAgentTargetKind = kind;
        _selectedShotSequence = shotSequence;
        _selectedReferenceAssetId = referenceAssetId;
        NotifyAgentTargetChanged();
    }

    private void RefreshSelectedAgentTarget()
    {
        bool isValid = _selectedAgentTargetKind switch
        {
            ProjectAgentTargetKind.Script => HasScript,
            ProjectAgentTargetKind.ScriptStage => HasScript,
            ProjectAgentTargetKind.Shot =>
                _selectedShotSequence is int shotSequence &&
                Shots.Any(shot => shot.Sequence == shotSequence),
            ProjectAgentTargetKind.ShotStage => HasShots,
            ProjectAgentTargetKind.ReferenceAsset =>
                _selectedReferenceAssetId is Guid referenceAssetId &&
                ReferenceAssets.Any(asset => asset.Id == referenceAssetId),
            ProjectAgentTargetKind.ReferenceAssetStage =>
                HasReferenceAssets,
            _ => false
        };

        if (!isValid)
        {
            _selectedAgentTargetKind = null;
            _selectedShotSequence = null;
            _selectedReferenceAssetId = null;
        }

        NotifyAgentTargetChanged();
    }

    private AgentTargetEligibility GetSelectedAgentTargetEligibility()
    {
        if (IsScratch || !IsLoaded)
        {
            return AgentTargetEligibility.Unavailable;
        }

        switch (_selectedAgentTargetKind)
        {
            case ProjectAgentTargetKind.Script:
            case ProjectAgentTargetKind.ScriptStage:
                if (!HasScript)
                {
                    return AgentTargetEligibility.Unavailable;
                }

                if (IsScriptFrozen ||
                    Stage is ProjectWorkspaceStage.ReferenceAssetsDraft or
                        ProjectWorkspaceStage.ShotDraft)
                {
                    return AgentTargetEligibility.Locked;
                }

                return Stage == ProjectWorkspaceStage.ScriptDraft
                    ? AgentTargetEligibility.Eligible
                    : AgentTargetEligibility.Unavailable;

            case ProjectAgentTargetKind.Shot
                when _selectedShotSequence is int shotSequence:
                if (!Shots.Any(shot => shot.Sequence == shotSequence))
                {
                    return AgentTargetEligibility.Unavailable;
                }

                return Stage == ProjectWorkspaceStage.ShotDraft
                    ? AgentTargetEligibility.Eligible
                    : AgentTargetEligibility.Unavailable;

            case ProjectAgentTargetKind.ShotStage:
                return Stage == ProjectWorkspaceStage.ShotDraft && HasShots
                    ? AgentTargetEligibility.Eligible
                    : AgentTargetEligibility.Unavailable;

            case ProjectAgentTargetKind.ReferenceAsset
                when _selectedReferenceAssetId is Guid referenceAssetId:
                if (!ReferenceAssets.Any(
                        asset => asset.Id == referenceAssetId))
                {
                    return AgentTargetEligibility.Unavailable;
                }

                return AreReferenceAssetsFrozen
                    ? AgentTargetEligibility.Locked
                    : Stage == ProjectWorkspaceStage.ReferenceAssetsDraft
                        ? AgentTargetEligibility.Eligible
                        : AgentTargetEligibility.Unavailable;

            case ProjectAgentTargetKind.ReferenceAssetStage:
                if (!HasReferenceAssets)
                {
                    return AgentTargetEligibility.Unavailable;
                }

                return AreReferenceAssetsFrozen
                    ? AgentTargetEligibility.Locked
                    : Stage == ProjectWorkspaceStage.ReferenceAssetsDraft
                        ? AgentTargetEligibility.Eligible
                        : AgentTargetEligibility.Unavailable;

            default:
                return AgentTargetEligibility.Unavailable;
        }
    }

    private ProjectAgentTargetDto? BuildSelectedAgentTarget()
    {
        switch (_selectedAgentTargetKind)
        {
            case ProjectAgentTargetKind.Script when HasScript:
            {
                string title = string.IsNullOrWhiteSpace(ScriptTitle)
                    ? "未命名剧本"
                    : ScriptTitle.Trim();
                return new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.Script,
                    null,
                    null,
                    LimitAgentTargetLabel($"剧本：{title}"));
            }
            case ProjectAgentTargetKind.ScriptStage when HasScript:
                return new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ScriptStage,
                    null,
                    null,
                    "剧本阶段 · 1 张卡");
            case ProjectAgentTargetKind.Shot
                when _selectedShotSequence is int shotSequence:
            {
                ShotDraftItemViewModel? shot = Shots.FirstOrDefault(
                    item => item.Sequence == shotSequence);

                if (shot is null)
                {
                    return null;
                }

                string description = string.IsNullOrWhiteSpace(shot.Description)
                    ? "未填写画面描述"
                    : shot.Description.Trim();
                return new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.Shot,
                    shot.Sequence,
                    null,
                    LimitAgentTargetLabel(
                        $"镜头 {shot.Sequence:00}：{description}"));
            }
            case ProjectAgentTargetKind.ReferenceAsset
                when _selectedReferenceAssetId is Guid referenceAssetId:
            {
                ReferenceAssetPromptItemViewModel? asset =
                    ReferenceAssets.FirstOrDefault(
                        item => item.Id == referenceAssetId);

                if (asset is null)
                {
                    return null;
                }

                string name = string.IsNullOrWhiteSpace(asset.Name)
                    ? "未命名参考设定"
                    : asset.Name.Trim();
                return new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ReferenceAsset,
                    null,
                    asset.Id,
                    LimitAgentTargetLabel(
                        $"参考设定 {asset.Sequence:00}：{name}"));
            }
            case ProjectAgentTargetKind.ReferenceAssetStage
                when HasReferenceAssets:
                return new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ReferenceAssetStage,
                    null,
                    null,
                    $"参考设定阶段 · {ReferenceAssets.Count} 张卡");
            case ProjectAgentTargetKind.ShotStage when HasShots:
                return new ProjectAgentTargetDto(
                    ProjectAgentTargetKind.ShotStage,
                    null,
                    null,
                    $"分镜阶段 · {Shots.Count} 张卡");
            default:
                return null;
        }
    }

    private static string LimitAgentTargetLabel(string value)
    {
        string label = value.Trim();
        return label.Length <=
                ProjectAgentConversationRules.MaxTargetLabelLength
            ? label
            : label[..ProjectAgentConversationRules.MaxTargetLabelLength];
    }

    private void ApplyAgentConversation(
        ProjectAgentConversationDto conversation,
        ProjectAgentRevisionProposalDto? activeProposal)
    {
        AgentConversationTurns.Clear();

        foreach (ProjectAgentTurnDto turn in conversation.Turns.OrderBy(
                     turn => turn.Sequence))
        {
            AgentConversationTurns.Add(
                new ProjectAgentTurnItemViewModel(turn));
        }

        _activeAgentProposal = activeProposal;
        OnPropertyChanged(nameof(HasAgentConversation));
        OnPropertyChanged(nameof(AgentConversationStatusText));
        NotifyAgentProposalStateChanged();
    }

    private void NotifyAgentTargetChanged()
    {
        OnPropertyChanged(nameof(SelectedAgentTargetKind));
        OnPropertyChanged(nameof(SelectedShotSequence));
        OnPropertyChanged(nameof(SelectedReferenceAssetId));
        OnPropertyChanged(nameof(IsScriptStageAgentTargetSelected));
        OnPropertyChanged(nameof(IsReferenceAssetStageAgentTargetSelected));
        OnPropertyChanged(nameof(IsShotStageAgentTargetSelected));
        OnPropertyChanged(nameof(HasAgentTarget));
        OnPropertyChanged(nameof(AgentTargetLabel));
        NotifyAgentTargetEligibilityChanged();
    }

    private void NotifyAgentTargetEligibilityChanged()
    {
        OnPropertyChanged(nameof(AgentTargetDescription));
        OnPropertyChanged(nameof(IsSelectedAgentTargetEligible));
        OnPropertyChanged(nameof(IsSelectedAgentTargetLocked));
        OnPropertyChanged(nameof(ShowAgentScriptReopen));
        OnPropertyChanged(nameof(ShowAgentReferenceAssetsReopen));
        OnPropertyChanged(nameof(AgentTargetLockTitle));
        OnPropertyChanged(nameof(AgentTargetLockDescription));
        OnPropertyChanged(nameof(AgentTargetReopenImpactText));
        OnPropertyChanged(nameof(CanEditAgentInstruction));
        OnPropertyChanged(nameof(CanSendAgentRequest));
    }

    private void NotifyAgentProposalStateChanged()
    {
        RebuildAgentProposalCards();
        OnPropertyChanged(nameof(HasActiveAgentProposal));
        OnPropertyChanged(nameof(AgentProposalSummary));
        OnPropertyChanged(nameof(AgentProposalTargetLabel));
        OnPropertyChanged(nameof(ActiveAgentProposalExpiresAtUtc));
        OnPropertyChanged(nameof(IsActiveAgentProposalStale));
        OnPropertyChanged(nameof(IsActiveAgentProposalExpired));
        OnPropertyChanged(nameof(AgentProposalRevisionText));
        OnPropertyChanged(nameof(HasAgentProposalCards));
        OnPropertyChanged(nameof(AgentProposalChangeSummary));
        OnPropertyChanged(nameof(AgentProposalApplyText));
        OnPropertyChanged(nameof(AgentProposalApplyAutomationName));
        OnPropertyChanged(nameof(AgentProposalWarningText));
        OnPropertyChanged(nameof(CanEditAgentInstruction));
        OnPropertyChanged(nameof(CanSendAgentRequest));
        OnPropertyChanged(nameof(CanApplyAgentProposal));
        OnPropertyChanged(nameof(CanDiscardAgentProposal));
    }

    private void RebuildAgentProposalCards()
    {
        AgentProposalCards.Clear();
        ProjectAgentRevisionProposalDto? proposal = _activeAgentProposal;

        if (proposal is null)
        {
            return;
        }

        switch (proposal.Target.Kind)
        {
            case ProjectAgentTargetKind.Script:
            case ProjectAgentTargetKind.ScriptStage:
                if (proposal.ProposedScript is ScriptDraftDto script)
                {
                    AgentProposalCards.Add(BuildScriptProposalCard(script));
                }
                break;

            case ProjectAgentTargetKind.Shot:
                if (proposal.ProposedShot is ShotDraftDto shot)
                {
                    ShotDraftDto? current = Shots.FirstOrDefault(
                        item => item.Sequence == shot.Sequence)?.ToDto();
                    string referenceUsage =
                        GetCurrentShotReferenceUsageText(shot.Sequence);
                    AgentProposalCards.Add(BuildShotProposalCard(
                        shot,
                        current,
                        current is null
                            ? AgentProposalCardChangeKind.Added
                            : AgentProposalCardChangeKind.Modified,
                        referenceUsage,
                        referenceUsage));
                }
                break;

            case ProjectAgentTargetKind.ReferenceAsset:
                if (proposal.ProposedReferenceAsset is
                    ReferenceAssetPromptDto asset)
                {
                    ReferenceAssetPromptDto? current = ReferenceAssets
                        .FirstOrDefault(item => item.Id == asset.Id)?.ToDto();
                    AgentProposalCards.Add(BuildReferenceAssetProposalCard(
                        asset,
                        current,
                        current is null
                            ? AgentProposalCardChangeKind.Added
                            : AgentProposalCardChangeKind.Modified));
                }
                break;

            case ProjectAgentTargetKind.ShotStage:
                BuildShotStageProposalCards(
                    proposal.ProposedShotStage);
                break;

            case ProjectAgentTargetKind.ReferenceAssetStage:
                BuildReferenceAssetStageProposalCards(
                    proposal.ProposedReferenceAssetStage ??
                    Array.Empty<ReferenceAssetPromptDto>());
                break;
        }
    }

    private AgentProposalCardItemViewModel BuildScriptProposalCard(
        ScriptDraftDto candidate)
    {
        ScriptDraftDto? current = TryBuildScriptDraft(out ScriptDraftDto? draft)
            ? draft
            : null;
        bool added = current is null;
        bool titleChanged = added || !string.Equals(
            current!.Title,
            candidate.Title,
            StringComparison.Ordinal);
        bool durationChanged = added ||
            current!.DurationSeconds != candidate.DurationSeconds;
        bool contentChanged = added || !string.Equals(
            current!.Content,
            candidate.Content,
            StringComparison.Ordinal);
        return new AgentProposalCardItemViewModel(
            "Workbench.Agent.Proposal.Card.Script",
            "完整候选剧本",
            added
                ? AgentProposalCardChangeKind.Added
                : titleChanged || durationChanged || contentChanged
                    ? AgentProposalCardChangeKind.Modified
                    : AgentProposalCardChangeKind.Unchanged,
            new[]
            {
                new AgentProposalFieldItemViewModel(
                    "标题",
                    candidate.Title,
                    titleChanged),
                new AgentProposalFieldItemViewModel(
                    "时长",
                    $"{candidate.DurationSeconds} 秒",
                    durationChanged),
                new AgentProposalFieldItemViewModel(
                    "正文",
                    candidate.Content,
                    contentChanged)
            });
    }

    private void BuildShotStageProposalCards(
        ShotStageContentDto? content)
    {
        IReadOnlyList<ShotDraftDto> candidates = content?.Shots ??
            Array.Empty<ShotDraftDto>();
        IReadOnlyList<ReferenceAssetShotUsageDto> proposedUsages =
            content?.ReferenceUsages ??
            Array.Empty<ReferenceAssetShotUsageDto>();
        Dictionary<int, ShotDraftDto> current = Shots.ToDictionary(
            item => item.Sequence,
            item => item.ToDto());
        Dictionary<int, ShotDraftDto> proposed = candidates.ToDictionary(
            item => item.Sequence);

        foreach (int sequence in current.Keys.Union(proposed.Keys).Order())
        {
            if (!proposed.TryGetValue(sequence, out ShotDraftDto? candidate))
            {
                AgentProposalCards.Add(BuildShotProposalCard(
                    current[sequence],
                    current[sequence],
                    AgentProposalCardChangeKind.Deleted,
                    GetCurrentShotReferenceUsageText(sequence),
                    GetCurrentShotReferenceUsageText(sequence)));
                continue;
            }

            current.TryGetValue(sequence, out ShotDraftDto? existing);
            AgentProposalCards.Add(BuildShotProposalCard(
                candidate,
                existing,
                existing is null
                    ? AgentProposalCardChangeKind.Added
                    : AgentProposalCardChangeKind.Modified,
                GetProposedShotReferenceUsageText(
                    sequence,
                    proposedUsages),
                existing is null
                    ? null
                    : GetCurrentShotReferenceUsageText(sequence)));
        }
    }

    private AgentProposalCardItemViewModel BuildShotProposalCard(
        ShotDraftDto candidate,
        ShotDraftDto? current,
        AgentProposalCardChangeKind requestedKind,
        string candidateReferenceUsage,
        string? currentReferenceUsage)
    {
        bool allChanged = requestedKind is
            AgentProposalCardChangeKind.Added or
            AgentProposalCardChangeKind.Deleted || current is null;
        bool timeChanged = allChanged || !string.Equals(
            current!.TimeRange,
            candidate.TimeRange,
            StringComparison.Ordinal);
        bool descriptionChanged = allChanged || !string.Equals(
            current!.Description,
            candidate.Description,
            StringComparison.Ordinal);
        bool promptChanged = allChanged || !string.Equals(
            current!.Prompt,
            candidate.Prompt,
            StringComparison.Ordinal);
        bool referenceUsageChanged = allChanged || !string.Equals(
            currentReferenceUsage,
            candidateReferenceUsage,
            StringComparison.Ordinal);
        AgentProposalCardChangeKind actualKind = requestedKind ==
                AgentProposalCardChangeKind.Modified &&
            !timeChanged && !descriptionChanged && !promptChanged &&
            !referenceUsageChanged
                ? AgentProposalCardChangeKind.Unchanged
                : requestedKind;
        return new AgentProposalCardItemViewModel(
            $"Workbench.Agent.Proposal.Card.Shot.{candidate.Sequence}",
            $"镜头 {candidate.Sequence:00}",
            actualKind,
            new[]
            {
                new AgentProposalFieldItemViewModel(
                    "时间范围", candidate.TimeRange, timeChanged),
                new AgentProposalFieldItemViewModel(
                    "画面描述", candidate.Description, descriptionChanged),
                new AgentProposalFieldItemViewModel(
                    "镜头提示词", candidate.Prompt, promptChanged),
                new AgentProposalFieldItemViewModel(
                    "关联参考设定",
                    candidateReferenceUsage,
                    referenceUsageChanged)
            });
    }

    private string GetCurrentShotReferenceUsageText(int shotSequence)
    {
        return FormatReferenceAssetUsage(
            ReferenceAssets
                .Where(asset =>
                    asset.SourceShotSequences.Contains(shotSequence))
                .Select(asset => asset.Id));
    }

    private string GetProposedShotReferenceUsageText(
        int shotSequence,
        IReadOnlyList<ReferenceAssetShotUsageDto> usages)
    {
        return FormatReferenceAssetUsage(
            usages
                .Where(usage =>
                    usage.SourceShotSequences.Contains(shotSequence))
                .Select(usage => usage.ReferenceAssetId));
    }

    private string FormatReferenceAssetUsage(IEnumerable<Guid> assetIds)
    {
        string[] labels = assetIds
            .Distinct()
            .Select(id =>
            {
                ReferenceAssetPromptItemViewModel? asset =
                    ReferenceAssets.FirstOrDefault(item => item.Id == id);
                return asset is null
                    ? $"参考设定 {id:N}"
                    : $"参考设定 {asset.Sequence:00}：{asset.Name}";
            })
            .ToArray();

        return labels.Length == 0 ? "无" : string.Join("、", labels);
    }

    private void BuildReferenceAssetStageProposalCards(
        IReadOnlyList<ReferenceAssetPromptDto> candidates)
    {
        Dictionary<Guid, ReferenceAssetPromptDto> current = ReferenceAssets
            .ToDictionary(item => item.Id, item => item.ToDto());
        Dictionary<Guid, ReferenceAssetPromptDto> proposed = candidates
            .ToDictionary(item => item.Id);
        IEnumerable<Guid> orderedIds = current.Keys.Union(proposed.Keys)
            .OrderBy(id => proposed.TryGetValue(id, out ReferenceAssetPromptDto? p)
                ? p.Sequence
                : current[id].Sequence);

        foreach (Guid id in orderedIds)
        {
            if (!proposed.TryGetValue(id, out ReferenceAssetPromptDto? candidate))
            {
                ReferenceAssetPromptDto deleted = current[id];
                AgentProposalCards.Add(BuildReferenceAssetProposalCard(
                    deleted,
                    deleted,
                    AgentProposalCardChangeKind.Deleted));
                continue;
            }

            current.TryGetValue(id, out ReferenceAssetPromptDto? existing);
            AgentProposalCards.Add(BuildReferenceAssetProposalCard(
                candidate,
                existing,
                existing is null
                    ? AgentProposalCardChangeKind.Added
                    : AgentProposalCardChangeKind.Modified));
        }
    }

    private AgentProposalCardItemViewModel BuildReferenceAssetProposalCard(
        ReferenceAssetPromptDto candidate,
        ReferenceAssetPromptDto? current,
        AgentProposalCardChangeKind requestedKind)
    {
        bool allChanged = requestedKind is
            AgentProposalCardChangeKind.Added or
            AgentProposalCardChangeKind.Deleted || current is null;
        bool kindChanged = allChanged || current!.Kind != candidate.Kind;
        bool nameChanged = allChanged || !string.Equals(
            current!.Name, candidate.Name, StringComparison.Ordinal);
        bool descriptionChanged = allChanged || !string.Equals(
            current!.Description,
            candidate.Description,
            StringComparison.Ordinal);
        bool sourcesChanged = allChanged || !current!.SourceShotSequences
            .SequenceEqual(candidate.SourceShotSequences);
        bool promptChanged = allChanged || !string.Equals(
            current!.Prompt, candidate.Prompt, StringComparison.Ordinal);
        bool imagesChanged = allChanged || !current!.ReferenceImages
            .Select(image => image.Id)
            .SequenceEqual(candidate.ReferenceImages.Select(image => image.Id));
        bool anyChanged = kindChanged || nameChanged || descriptionChanged ||
            sourcesChanged || promptChanged || imagesChanged;
        AgentProposalCardChangeKind actualKind = requestedKind ==
                AgentProposalCardChangeKind.Modified && !anyChanged
            ? AgentProposalCardChangeKind.Unchanged
            : requestedKind;
        string sourceText = candidate.SourceShotSequences.Count == 0
            ? "未关联镜头"
            : string.Join("、", candidate.SourceShotSequences.Select(
                sequence => sequence.ToString("00")));
        string imageText = candidate.ReferenceImages.Count == 0
            ? "无"
            : string.Join("、", candidate.ReferenceImages.Select(
                image => image.FileName));
        string? impact = requestedKind == AgentProposalCardChangeKind.Deleted
            ? $"删除此项将同时移除 {candidate.ReferenceImages.Count} 张本地参考图片。"
            : null;
        return new AgentProposalCardItemViewModel(
            $"Workbench.Agent.Proposal.Card.ReferenceAsset.{candidate.Id:N}",
            $"参考设定 {candidate.Sequence:00} · {candidate.Name}",
            actualKind,
            new[]
            {
                new AgentProposalFieldItemViewModel(
                    "种类", GetReferenceAssetKindText(candidate.Kind), kindChanged),
                new AgentProposalFieldItemViewModel(
                    "名称", candidate.Name, nameChanged),
                new AgentProposalFieldItemViewModel(
                    "描述", candidate.Description, descriptionChanged),
                new AgentProposalFieldItemViewModel(
                    "关联镜头", sourceText, sourcesChanged),
                new AgentProposalFieldItemViewModel(
                    "提示词", candidate.Prompt, promptChanged),
                new AgentProposalFieldItemViewModel(
                    "参考图片", imageText, imagesChanged)
            },
            impact);
    }

    private static string GetReferenceAssetKindText(ReferenceAssetKind kind)
    {
        return kind switch
        {
            ReferenceAssetKind.Character => "角色",
            ReferenceAssetKind.Outfit => "服装",
            ReferenceAssetKind.Prop => "道具",
            ReferenceAssetKind.Location => "地点",
            ReferenceAssetKind.Vehicle => "载具",
            ReferenceAssetKind.Creature => "生物",
            ReferenceAssetKind.Graphic => "图形元素",
            ReferenceAssetKind.VisualStyle => "视觉风格",
            _ => "其他"
        };
    }

    private void UpdateWorkspaceRevision(long workspaceRevision)
    {
        if (_workspaceRevision == workspaceRevision)
        {
            return;
        }

        _workspaceRevision = workspaceRevision;
        OnPropertyChanged(nameof(WorkspaceRevision));
        NotifyAgentProposalStateChanged();
    }

    private void SetAgentPanelFailure(
        string message,
        bool keepProposalState = false)
    {
        _agentErrorCode = null;
        OnPropertyChanged(nameof(AgentErrorCode));
        AgentErrorMessage = message;
        AgentServiceState =
            keepProposalState && HasActiveAgentProposal
                ? IsActiveAgentProposalExpired
                    ? ProjectAgentPanelServiceState.ProposalExpired
                    : ProjectAgentPanelServiceState.ProposalReady
                : ProjectAgentPanelServiceState.RequestFailed;
    }

    private void SetAgentServiceError(ProjectWorkspaceError error)
    {
        _agentErrorCode = error.Code;
        OnPropertyChanged(nameof(AgentErrorCode));
        AgentErrorMessage = MapErrorMessage(error.Code);
        AgentServiceState = error.Code switch
        {
            ProjectWorkspaceErrorCode.ProviderNotConfigured =>
                ProjectAgentPanelServiceState.NotConfigured,
            ProjectWorkspaceErrorCode.ProviderDisabled or
            ProjectWorkspaceErrorCode.ModelNotConfigured or
            ProjectWorkspaceErrorCode.ApiKeyUnavailable or
            ProjectWorkspaceErrorCode.UnsupportedProviderProtocol or
            ProjectWorkspaceErrorCode.InvalidProviderEndpoint or
            ProjectWorkspaceErrorCode.ReasoningOverrideUnsupported =>
                ProjectAgentPanelServiceState.ConfigurationUnavailable,
            _ => ProjectAgentPanelServiceState.RequestFailed
        };
    }

    private static bool IsTerminalProposalError(
        ProjectWorkspaceErrorCode errorCode)
    {
        return errorCode is
            ProjectWorkspaceErrorCode.AgentProposalNotFound or
            ProjectWorkspaceErrorCode.AgentProposalExpired or
            ProjectWorkspaceErrorCode.AgentProposalAlreadyResolved;
    }

    private bool IsValidAgentConversationResult(
        ProjectAgentConversationResult? result)
    {
        if (result is null ||
            !IsValidAgentConversation(result.Conversation) ||
            (result.ActiveProposal is not null &&
             !IsValidAgentProposal(result.ActiveProposal)))
        {
            return false;
        }

        return result.IsSuccess
            ? result.Error is null
            : result.Error is not null;
    }

    private bool IsValidPrepareAgentResult(
        PrepareProjectAgentRevisionResult? result)
    {
        if (result is null ||
            !IsValidAgentConversation(result.Conversation) ||
            (result.Proposal is not null &&
             !IsValidAgentProposal(result.Proposal)))
        {
            return false;
        }

        return result.IsSuccess
            ? result.Error is null && result.Proposal is not null
            : result.Error is not null;
    }

    private bool IsValidApplyAgentResult(
        ApplyProjectAgentRevisionResult? result)
    {
        if (result is null ||
            result.Workspace is null ||
            result.Workspace.ProjectId != ProjectId ||
            !IsValidAgentConversation(result.Conversation))
        {
            return false;
        }

        return result.IsSuccess
            ? result.Error is null
            : result.Error is not null;
    }

    private bool IsValidAgentConversation(
        ProjectAgentConversationDto? conversation)
    {
        if (conversation is null ||
            conversation.ProjectId != ProjectId ||
            conversation.Turns is null ||
            conversation.Turns.Count >
                ProjectAgentConversationRules.MaxStoredTurns)
        {
            return false;
        }

        HashSet<Guid> turnIds = new();
        HashSet<long> turnSequences = new();

        foreach (ProjectAgentTurnDto? turn in conversation.Turns)
        {
            if (turn is null ||
                turn.Id == Guid.Empty ||
                !turnIds.Add(turn.Id) ||
                turn.Sequence <= 0 ||
                !turnSequences.Add(turn.Sequence) ||
                !IsValidAgentTarget(turn.Target) ||
                turn.UserInstruction is null)
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidAgentProposal(
        ProjectAgentRevisionProposalDto proposal)
    {
        if (proposal.ProposalId == Guid.Empty ||
            proposal.TurnId == Guid.Empty ||
            proposal.ProjectId != ProjectId ||
            proposal.ExpectedWorkspaceRevision < 0 ||
            !IsValidAgentTarget(proposal.Target) ||
            string.IsNullOrWhiteSpace(proposal.Summary))
        {
            return false;
        }

        return proposal.Target.Kind switch
        {
            ProjectAgentTargetKind.Script or
            ProjectAgentTargetKind.ScriptStage =>
                proposal.ProposedScript is not null &&
                proposal.ProposedShot is null &&
                proposal.ProposedReferenceAsset is null &&
                proposal.ProposedShotStage is null &&
                proposal.ProposedReferenceAssetStage is null,
            ProjectAgentTargetKind.Shot =>
                proposal.ProposedScript is null &&
                proposal.ProposedShot is not null &&
                proposal.ProposedReferenceAsset is null &&
                proposal.ProposedShotStage is null &&
                proposal.ProposedReferenceAssetStage is null,
            ProjectAgentTargetKind.ReferenceAsset =>
                proposal.ProposedScript is null &&
                proposal.ProposedShot is null &&
                proposal.ProposedReferenceAsset is not null &&
                proposal.ProposedShotStage is null &&
                proposal.ProposedReferenceAssetStage is null,
            ProjectAgentTargetKind.ReferenceAssetStage =>
                proposal.ProposedScript is null &&
                proposal.ProposedShot is null &&
                proposal.ProposedReferenceAsset is null &&
                proposal.ProposedShotStage is null &&
                proposal.ProposedReferenceAssetStage is not null,
            ProjectAgentTargetKind.ShotStage =>
                proposal.ProposedScript is null &&
                proposal.ProposedShot is null &&
                proposal.ProposedReferenceAsset is null &&
                proposal.ProposedShotStage is not null &&
                proposal.ProposedReferenceAssetStage is null,
            _ => false
        };
    }

    private static bool IsValidAgentTarget(ProjectAgentTargetDto? target)
    {
        if (target is null ||
            string.IsNullOrWhiteSpace(target.LabelSnapshot) ||
            target.LabelSnapshot.Length >
                ProjectAgentConversationRules.MaxTargetLabelLength)
        {
            return false;
        }

        return target.Kind switch
        {
            ProjectAgentTargetKind.Script or
            ProjectAgentTargetKind.ScriptStage or
            ProjectAgentTargetKind.ReferenceAssetStage or
            ProjectAgentTargetKind.ShotStage =>
                target.ShotSequence is null &&
                target.ReferenceAssetId is null,
            ProjectAgentTargetKind.Shot =>
                target.ShotSequence > 0 &&
                target.ReferenceAssetId is null,
            ProjectAgentTargetKind.ReferenceAsset =>
                target.ShotSequence is null &&
                target.ReferenceAssetId is Guid referenceAssetId &&
                referenceAssetId != Guid.Empty,
            _ => false
        };
    }

    private bool IsValidWorkspace(ProjectWorkspaceDto? workspace)
    {
        if (workspace is null ||
            ProjectId is not Guid projectId ||
            workspace.ProjectId != projectId ||
            workspace.WorkspaceRevision < 0 ||
            workspace.Brief is null ||
            workspace.Shots is null ||
            workspace.ReferenceAssets is null)
        {
            return false;
        }

        if (workspace.Script is not null &&
            !IsValidScriptDraft(workspace.Script))
        {
            return false;
        }

        HashSet<int> shotSequences = new();

        foreach (ShotDraftDto? shot in workspace.Shots)
        {
            if (shot is null ||
                shot.Sequence <= 0 ||
                !shotSequences.Add(shot.Sequence) ||
                string.IsNullOrWhiteSpace(shot.TimeRange) ||
                string.IsNullOrWhiteSpace(shot.Description) ||
                string.IsNullOrWhiteSpace(shot.Prompt))
            {
                return false;
            }
        }

        HashSet<Guid> assetIds = new();
        HashSet<int> assetSequences = new();

        foreach (ReferenceAssetPromptDto? asset in workspace.ReferenceAssets)
        {
            if (asset is null ||
                asset.Id == Guid.Empty ||
                !assetIds.Add(asset.Id) ||
                asset.Sequence <= 0 ||
                !assetSequences.Add(asset.Sequence) ||
                string.IsNullOrWhiteSpace(asset.Name) ||
                string.IsNullOrWhiteSpace(asset.Description) ||
                string.IsNullOrWhiteSpace(asset.Prompt) ||
                asset.SourceShotSequences is null ||
                asset.SourceShotSequences.Any(
                    sequence => !shotSequences.Contains(sequence)) ||
                asset.ReferenceImages is null ||
                asset.ReferenceImages.Count >
                    ReferenceImageRules.MaxImagesPerAsset)
            {
                return false;
            }

            HashSet<Guid> imageIds = new();

            foreach (ReferenceImageAttachmentDto? image in
                     asset.ReferenceImages)
            {
                if (image is null ||
                    image.Id == Guid.Empty ||
                    !imageIds.Add(image.Id) ||
                    string.IsNullOrWhiteSpace(image.FileName) ||
                    string.IsNullOrWhiteSpace(image.LocalPath) ||
                    image.SizeBytes <= 0 ||
                    image.SizeBytes > ReferenceImageRules.MaxImageBytes)
                {
                    return false;
                }
            }
        }

        return workspace.Stage switch
        {
            ProjectWorkspaceStage.Brief =>
                workspace.Script is null &&
                workspace.Shots.Count == 0 &&
                workspace.ReferenceAssets.Count == 0 &&
                !workspace.IsScriptFrozen &&
                !workspace.AreReferenceAssetsFrozen,
            ProjectWorkspaceStage.ScriptDraft =>
                workspace.Script is not null &&
                workspace.Shots.Count == 0 &&
                workspace.ReferenceAssets.Count == 0 &&
                !workspace.IsScriptFrozen &&
                !workspace.AreReferenceAssetsFrozen,
            ProjectWorkspaceStage.ReferenceAssetsDraft =>
                workspace.Script is not null &&
                workspace.Shots.Count == 0 &&
                workspace.IsScriptFrozen &&
                !workspace.AreReferenceAssetsFrozen,
            ProjectWorkspaceStage.ShotDraft =>
                workspace.Script is not null &&
                workspace.Shots.Count > 0 &&
                workspace.IsScriptFrozen &&
                workspace.AreReferenceAssetsFrozen,
            _ => false
        };
    }

    private static bool IsValidScriptDraft(ScriptDraftDto script)
    {
        return !string.IsNullOrWhiteSpace(script.Title) &&
            script.DurationSeconds > 0 &&
            script.DurationSeconds <= MaxScriptDurationSeconds &&
            !string.IsNullOrWhiteSpace(script.Content);
    }

    private static bool IsValidResult(ProjectWorkspaceResult? result)
    {
        if (result is null || result.Workspace is null)
        {
            return false;
        }

        return result.IsSuccess
            ? result.Error is null
            : result.Error is not null;
    }

    private static bool IsValidProjectResult(
        ProjectResult<ProjectSummaryDto>? result)
    {
        if (result is null)
        {
            return false;
        }

        return result.IsSuccess
            ? result.Value is not null &&
                result.Value.Id != Guid.Empty &&
                !string.IsNullOrWhiteSpace(result.Value.Name) &&
                result.Error is null
            : result.Value is null && result.Error is not null;
    }

    private Guid RequireProjectId()
    {
        return ProjectId ?? throw new InvalidOperationException(
            "A project must be created before calling this operation.");
    }

    private ScriptDraftDto BuildScriptDraft()
    {
        if (!TryBuildScriptDraft(out ScriptDraftDto? draft))
        {
            throw new InvalidOperationException(
                "The script duration must be a positive integer.");
        }

        return draft!;
    }

    private bool TryBuildScriptDraft(out ScriptDraftDto? draft)
    {
        draft = null;

        if (!TryParseDuration(out int durationSeconds) ||
            string.IsNullOrWhiteSpace(ScriptTitle) ||
            string.IsNullOrWhiteSpace(ScriptContent))
        {
            return false;
        }

        draft = new ScriptDraftDto(
            ScriptTitle.Trim(),
            durationSeconds,
            ScriptContent.Trim());
        return true;
    }

    private bool TryParseDuration(out int durationSeconds)
    {
        return int.TryParse(
                ScriptDurationSecondsText,
                out durationSeconds) &&
            durationSeconds > 0 &&
            durationSeconds <= MaxScriptDurationSeconds;
    }

    private IReadOnlyList<ShotDraftDto> BuildShotDraft()
    {
        return Shots
            .Select(shot => shot.ToDto())
            .ToArray();
    }

    private IReadOnlyList<ReferenceAssetPromptDto> BuildReferenceAssetDraft()
    {
        return ReferenceAssets
            .Select(prompt => prompt.ToDto())
            .ToArray();
    }

    private void OnPersistedDraftChanged()
    {
        if (_isApplyingWorkspace ||
            _autosaveStopped ||
            _isDisposed ||
            !IsLoaded ||
            IsScratch)
        {
            return;
        }

        long version = ++_editVersion;
        SaveErrorMessage = null;
        SaveState = ProjectDraftSaveState.Pending;

        CancellationTokenSource source = new();
        CancellationTokenSource? previous = _debounceCancellation;
        _debounceCancellation = source;
        previous?.Cancel();
        _debounceTask = DebounceAndSaveAsync(version, source);
    }

    private async Task DebounceAndSaveAsync(
        long version,
        CancellationTokenSource source)
    {
        try
        {
            await Task.Delay(AutosaveDelayMilliseconds, source.Token);
            await SaveLatestDraftAsync(
                version,
                force: false,
                source.Token);
        }
        catch (OperationCanceledException)
            when (source.IsCancellationRequested)
        {
        }
        catch
        {
            SetSaveFailure(
                "保存失败，修改仍保留在窗口中，但尚未写入本机。");
        }
        finally
        {
            if (ReferenceEquals(_debounceCancellation, source))
            {
                _debounceCancellation = null;
            }

            source.Dispose();
        }
    }

    private async Task<bool> SaveLatestDraftAsync(
        long requestedVersion,
        bool force,
        CancellationToken cancellationToken)
    {
        if (IsScratch)
        {
            return true;
        }

        await _saveGate.WaitAsync(cancellationToken);

        try
        {
            if (!force && requestedVersion != _editVersion)
            {
                return true;
            }

            if (_savedVersion == _editVersion)
            {
                SaveErrorMessage = null;
                SaveState = ProjectDraftSaveState.Saved;
                return true;
            }

            long savingVersion = _editVersion;

            if (!TryBuildSaveCommand(
                    out SaveProjectWorkspaceDraftCommand? command,
                    out string? validationMessage))
            {
                SetSaveInvalid(validationMessage!);
                return false;
            }

            SaveState = ProjectDraftSaveState.Saving;
            ProjectWorkspaceResult result = await _workspaceService
                .SaveDraftAsync(command!, cancellationToken);

            if (!IsValidResult(result))
            {
                SetSaveFailure(
                    "项目保存服务返回了无效结果，当前修改尚未写入本机。");
                return false;
            }

            if (!result.IsSuccess)
            {
                SetSaveServiceError(result.Error!);
                return false;
            }

            if (result.Workspace.ProjectId != RequireProjectId())
            {
                SetSaveFailure(
                    "项目保存服务返回了错误的项目，当前修改状态无法确认。");
                return false;
            }

            UpdateWorkspaceRevision(result.Workspace.WorkspaceRevision);

            if (savingVersion == _editVersion)
            {
                _savedVersion = savingVersion;
                SaveErrorMessage = null;
                SaveState = ProjectDraftSaveState.Saved;
            }
            else
            {
                SaveState = ProjectDraftSaveState.Pending;
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetSaveFailure(
                "保存失败，修改仍保留在窗口中，但尚未写入本机。");
            return false;
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private bool TryBuildSaveCommand(
        out SaveProjectWorkspaceDraftCommand? command,
        out string? validationMessage)
    {
        command = null;
        validationMessage = null;
        ScriptDraftDto? script = null;

        if (Stage != ProjectWorkspaceStage.Brief &&
            !TryBuildScriptDraft(out script))
        {
            validationMessage =
                "请填写标题、正文和 1–600 秒的有效时长；当前修改尚未保存。";
            return false;
        }

        IReadOnlyList<ShotDraftDto>? shots =
            Stage == ProjectWorkspaceStage.ShotDraft
                ? BuildShotDraft()
                : null;
        IReadOnlyList<ReferenceAssetPromptDto>? referenceAssets =
            Stage is ProjectWorkspaceStage.ReferenceAssetsDraft or
                ProjectWorkspaceStage.ShotDraft
                ? BuildReferenceAssetDraft()
                : null;

        command = new SaveProjectWorkspaceDraftCommand(
            RequireProjectId(),
            Stage,
            Brief,
            script,
            shots,
            referenceAssets,
            IsScriptFrozen,
            AreReferenceAssetsFrozen);
        return true;
    }

    private void Shot_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(ShotDraftItemViewModel.TimeRange) or
            nameof(ShotDraftItemViewModel.Description) or
            nameof(ShotDraftItemViewModel.Prompt))
        {
            if (sender is ShotDraftItemViewModel shot &&
                IsShotAgentTargetSelected(shot.Sequence))
            {
                OnPropertyChanged(nameof(AgentTargetLabel));
            }

            OnPersistedDraftChanged();
        }
    }

    private void ReferenceAsset_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(ReferenceAssetPromptItemViewModel.SelectedKindIndex) or
            nameof(ReferenceAssetPromptItemViewModel.Name) or
            nameof(ReferenceAssetPromptItemViewModel.Description) or
            nameof(ReferenceAssetPromptItemViewModel.Prompt))
        {
            if (sender is ReferenceAssetPromptItemViewModel asset &&
                IsReferenceAssetAgentTargetSelected(asset.Id))
            {
                OnPropertyChanged(nameof(AgentTargetLabel));
            }

            if (e.PropertyName ==
                nameof(ReferenceAssetPromptItemViewModel.Name))
            {
                foreach (ShotLaneItemViewModel lane in ShotLanes)
                {
                    lane.NotifyReferenceAssetsTextChanged();
                }
            }

            OnPersistedDraftChanged();
        }
    }

    private void UnsubscribeDraftItems()
    {
        foreach (ShotDraftItemViewModel shot in Shots)
        {
            shot.PropertyChanged -= Shot_PropertyChanged;
        }

        foreach (ReferenceAssetPromptItemViewModel prompt in ReferenceAssets)
        {
            prompt.PropertyChanged -= ReferenceAsset_PropertyChanged;
        }
    }

    private void CancelPendingDebounce()
    {
        _debounceCancellation?.Cancel();
    }

    private async Task AwaitDebounceCompletionAsync(
        CancellationToken cancellationToken)
    {
        Task pending = _debounceTask;

        try
        {
            await pending.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void SetSaveInvalid(string message)
    {
        SaveErrorMessage = message;
        SaveState = ProjectDraftSaveState.Invalid;
    }

    private void SetSaveFailure(string message)
    {
        SaveErrorMessage = message;
        SaveState = ProjectDraftSaveState.Failed;
    }

    private void SetSaveServiceError(ProjectWorkspaceError error)
    {
        string message = error.Code switch
        {
            ProjectWorkspaceErrorCode.InvalidBrief or
            ProjectWorkspaceErrorCode.InvalidScript or
            ProjectWorkspaceErrorCode.InvalidShots or
            ProjectWorkspaceErrorCode.InvalidReferenceAssets or
            ProjectWorkspaceErrorCode.InvalidStage =>
                "当前内容无效，未写入本机。请检查标记的内容后重试。",
            ProjectWorkspaceErrorCode.ProjectNotFound =>
                "项目已不存在，无法保存草稿。",
            ProjectWorkspaceErrorCode.StorageUnavailable =>
                "无法访问项目存储位置，当前修改尚未保存。",
            ProjectWorkspaceErrorCode.StorageCorrupted =>
                "项目数据已损坏；为避免覆盖，当前修改尚未保存。",
            ProjectWorkspaceErrorCode.UnsupportedStorageVersion =>
                "项目数据由较新版本创建，当前版本不会覆盖。",
            _ => "保存失败，修改仍保留在窗口中，但尚未写入本机。"
        };

        if (error.Code is
            ProjectWorkspaceErrorCode.InvalidBrief or
            ProjectWorkspaceErrorCode.InvalidScript or
            ProjectWorkspaceErrorCode.InvalidShots or
            ProjectWorkspaceErrorCode.InvalidReferenceAssets or
            ProjectWorkspaceErrorCode.InvalidStage)
        {
            SetSaveInvalid(message);
            return;
        }

        SetSaveFailure(message);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
    }

    private void SetProjectCreationError(ProjectError error)
    {
        ErrorCode = null;
        ErrorMessage = error.Code switch
        {
            ProjectErrorCode.InvalidInitialScript =>
                "请填写标题、正文和 1–600 秒的有效时长后再创建项目。",
            ProjectErrorCode.DuplicateName =>
                "已经存在同名项目。请修改剧本标题后重试；临时草稿仍保留在当前窗口。",
            ProjectErrorCode.StorageUnavailable =>
                "无法访问项目存储位置，项目尚未创建；临时草稿仍保留在当前窗口。",
            ProjectErrorCode.StorageCorrupted =>
                "项目存储已损坏，项目尚未创建；临时草稿仍保留在当前窗口。",
            ProjectErrorCode.UnsupportedStorageVersion =>
                "项目数据由较新版本创建，当前版本无法创建新项目。",
            _ => "项目尚未创建，临时草稿仍保留在当前窗口。"
        };
        OnPropertyChanged(nameof(NeedsProviderConfiguration));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    private void SetServiceError(ProjectWorkspaceError error)
    {
        ErrorCode = error.Code;
        ErrorMessage = MapErrorMessage(error.Code);
        OnPropertyChanged(nameof(NeedsProviderConfiguration));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    private void SetUnexpectedError()
    {
        ErrorCode = null;
        ErrorMessage = "暂时无法完成操作，请稍后重试。现有草稿未被更改。";
        OnPropertyChanged(nameof(NeedsProviderConfiguration));
        OnPropertyChanged(nameof(ErrorTitle));
    }

    private static string MapErrorMessage(
        ProjectWorkspaceErrorCode errorCode)
    {
        return errorCode switch
        {
            ProjectWorkspaceErrorCode.InvalidProjectId =>
                "项目无效，无法打开工作台。",
            ProjectWorkspaceErrorCode.ProjectNotFound =>
                "项目已不存在，无法保存或打开工作台。",
            ProjectWorkspaceErrorCode.InvalidBrief =>
                "请先输入要创作的视频主题、受众或关键要求。",
            ProjectWorkspaceErrorCode.InvalidScript =>
                "剧本内容不完整，请检查标题、时长和正文后重试。",
            ProjectWorkspaceErrorCode.InvalidShots =>
                "分镜内容不完整，请检查每个镜头的时间、描述和提示词。",
            ProjectWorkspaceErrorCode.InvalidReferenceAssets =>
                "参考图设定内容不完整，请检查类型、名称、描述和提示词。",
            ProjectWorkspaceErrorCode.ReferenceAssetNotFound =>
                "所选参考图卡已不存在，请查看最新工作台后重试。",
            ProjectWorkspaceErrorCode.InvalidReferenceImage =>
                "只能导入 PNG、JPG 或 JPEG 图片，且单张不能超过 15 MB。",
            ProjectWorkspaceErrorCode.ReferenceImageNotFound =>
                "所选参考图片已不存在，请查看最新工作台后重试。",
            ProjectWorkspaceErrorCode.ReferenceImageLimitExceeded =>
                "每张参考图卡最多保存 8 张图片，请先移除不需要的图片。",
            ProjectWorkspaceErrorCode.InvalidStage =>
                "当前工作台步骤已变化，此操作现在不可用。",
            ProjectWorkspaceErrorCode.InvalidReopenTarget =>
                "当前阶段不能重新编辑所选内容。",
            ProjectWorkspaceErrorCode.WorkspaceChanged =>
                "工作台已发生变化，请查看最新内容后重试。",
            ProjectWorkspaceErrorCode.UpstreamFrozen =>
                "所选上游卡片已冻结。请先使用相应的“重新编辑剧本”或“重新编辑分镜”确认回退，再发送 Agent 请求；回退会按确认框说明清除下游内容。",
            ProjectWorkspaceErrorCode.ProviderNotConfigured =>
                "尚未配置模型服务。请返回项目中心并在设置中添加供应商。",
            ProjectWorkspaceErrorCode.ProviderDisabled =>
                "当前模型供应商未启用。请在设置中启用后重试。",
            ProjectWorkspaceErrorCode.ModelNotConfigured =>
                "当前供应商没有可用模型。请在设置中添加并选择模型。",
            ProjectWorkspaceErrorCode.ApiKeyUnavailable =>
                "当前模型服务缺少 API Key。请在设置中补充密钥。",
            ProjectWorkspaceErrorCode.UnsupportedProviderProtocol =>
                "当前供应商协议暂不支持工作台生成，请检查模型服务设置。",
            ProjectWorkspaceErrorCode.InvalidProviderEndpoint =>
                "当前模型服务地址无效，请检查 Base URL 设置。",
            ProjectWorkspaceErrorCode.ReasoningOverrideUnsupported =>
                "当前模型不支持所选思考强度。请选择“默认”后重试。",
            ProjectWorkspaceErrorCode.ProviderSettingsUnavailable =>
                "暂时无法读取模型服务设置，请稍后重试。",
            ProjectWorkspaceErrorCode.StorageUnavailable =>
                "无法访问项目存储位置，当前修改尚未保存。",
            ProjectWorkspaceErrorCode.StorageCorrupted =>
                "项目数据已损坏；为避免覆盖，当前修改尚未保存。",
            ProjectWorkspaceErrorCode.UnsupportedStorageVersion =>
                "项目数据由较新版本创建，当前版本不会覆盖。",
            ProjectWorkspaceErrorCode.RequestTimedOut =>
                "模型请求超时。现有草稿未被更改，请稍后重试。",
            ProjectWorkspaceErrorCode.RateLimited =>
                "模型服务当前请求过多。现有草稿未被更改，请稍后重试。",
            ProjectWorkspaceErrorCode.RemoteRequestFailed =>
                "模型服务请求失败。现有草稿未被更改，请检查配置后重试。",
            ProjectWorkspaceErrorCode.InvalidAgentResponse =>
                "模型返回的内容无法用于当前步骤。现有草稿未被更改。",
            ProjectWorkspaceErrorCode.InvalidAgentTarget =>
                "所选卡片已变化，请重新选择后再发送。",
            ProjectWorkspaceErrorCode.InvalidAgentRequest =>
                "Agent 请求内容无效，请检查输入后重试。",
            ProjectWorkspaceErrorCode.AgentRequestInProgress =>
                "此项目已有 Agent 请求正在进行，请稍后重试。",
            ProjectWorkspaceErrorCode.AgentProposalPending =>
                "此项目已有待处理提案，请先应用或暂不修改。",
            ProjectWorkspaceErrorCode.AgentProposalNotFound =>
                "待处理提案已不存在，请重新发送请求。",
            ProjectWorkspaceErrorCode.AgentProposalExpired =>
                "待处理提案已过期，请重新发送请求。",
            ProjectWorkspaceErrorCode.AgentProposalAlreadyResolved =>
                "待处理提案已经处理，请查看最新项目历史。",
            ProjectWorkspaceErrorCode.AgentRequestInterrupted =>
                "上次 Agent 请求被中断，现有卡片未被修改。",
            _ => "操作未完成。现有草稿未被更改，请稍后重试。"
        };
    }

    private void NotifyWorkspaceStateChanged()
    {
        OnPropertyChanged(nameof(HasScript));
        OnPropertyChanged(nameof(HasShots));
        OnPropertyChanged(nameof(HasReferenceAssets));
        OnPropertyChanged(nameof(IsReferenceAssetsEmpty));
        OnPropertyChanged(nameof(IsInitialStage));
        OnPropertyChanged(nameof(ScriptStatusText));
        OnPropertyChanged(nameof(ShotsStatusText));
        OnPropertyChanged(nameof(ReferenceAssetsStatusText));
        OnPropertyChanged(nameof(HasDurationValidationError));
        NotifyActionAvailabilityChanged();
    }

    private void NotifyLifecycleTransitionStateChanged()
    {
        OnPropertyChanged(nameof(IsLifecycleTransitionPending));
        OnPropertyChanged(nameof(IsInteractionEnabled));
        NotifyActionAvailabilityChanged();
    }

    private void NotifyActionAvailabilityChanged()
    {
        OnPropertyChanged(nameof(IsScriptEditorReadOnly));
        OnPropertyChanged(nameof(AreShotEditorsReadOnly));
        OnPropertyChanged(nameof(AreReferenceAssetEditorsReadOnly));
        OnPropertyChanged(nameof(AreReferenceAssetMediaEditorsReadOnly));
        OnPropertyChanged(nameof(ShowScriptActions));
        OnPropertyChanged(nameof(ShowShotActions));
        OnPropertyChanged(nameof(ShowReferenceAssetActions));
        OnPropertyChanged(nameof(ShowScriptReopen));
        OnPropertyChanged(nameof(ShowReferenceAssetsReopen));
        OnPropertyChanged(nameof(CanReopenScript));
        OnPropertyChanged(nameof(CanReopenReferenceAssets));
        OnPropertyChanged(nameof(CanGenerateScript));
        OnPropertyChanged(nameof(CanGenerateShots));
        OnPropertyChanged(nameof(CanGenerateReferenceAssets));
        OnPropertyChanged(nameof(CanOpenExecutionSelector));
        OnPropertyChanged(nameof(CanSelectExecutionModel));
        OnPropertyChanged(nameof(CanSelectExecutionReasoning));
        NotifyAgentTargetEligibilityChanged();
        OnPropertyChanged(nameof(CanApplyAgentProposal));
        OnPropertyChanged(nameof(CanDiscardAgentProposal));
        OnPropertyChanged(nameof(IsScriptDraftValid));
        OnPropertyChanged(nameof(ConfirmScriptText));
        UpdateItemReadOnlyStates();
    }

    private void UpdateItemReadOnlyStates()
    {
        bool shotsReadOnly = AreShotEditorsReadOnly;

        foreach (ShotDraftItemViewModel shot in Shots)
        {
            shot.SetReadOnly(shotsReadOnly);
        }

        bool assetsReadOnly = AreReferenceAssetEditorsReadOnly;
        bool assetMediaReadOnly = AreReferenceAssetMediaEditorsReadOnly;

        foreach (ReferenceAssetPromptItemViewModel prompt in ReferenceAssets)
        {
            prompt.SetReadOnly(assetsReadOnly, assetMediaReadOnly);
        }
    }

    private bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}
