using AIPromptManager.Providers;
using System;
using System.ComponentModel;

namespace AIPromptManager.Presentation;

public enum ProjectWorkbenchOperation
{
    None,
    Loading,
    LoadingAgentConversation,
    GeneratingScript,
    CreatingProjectFromScript,
    GeneratingShots,
    GeneratingSegments,
    GeneratingReferenceAssets,
    ImportingReferenceImages,
    RemovingReferenceImage,
    ExportingReferenceImage,
    ReopeningScript,
    ReopeningReferenceAssets,
    ReopeningShots,
    PreparingAgentRevision,
    ApplyingAgentRevision,
    DiscardingAgentRevision
}

public enum ReferenceImageTransferState
{
    Idle,
    DragOverAccepted,
    DragOverRejected,
    Importing,
    PreparingDragExport,
    DraggingOut,
    Completed,
    Cancelled,
    Failed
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
