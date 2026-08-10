using AIPromptManager.Providers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Presentation;

public enum ProviderEditorMode
{
    None,
    Create,
    Edit
}

public enum SettingsFeedbackKind
{
    None,
    Information,
    Success,
    Warning,
    Error
}

public sealed record ProviderOperationOutcome(
    bool IsSuccess,
    bool DidChange,
    ProviderErrorCode? ErrorCode)
{
    public static ProviderOperationOutcome Success()
    {
        return new ProviderOperationOutcome(true, true, null);
    }

    public static ProviderOperationOutcome Failure(
        ProviderErrorCode? errorCode = null,
        bool didChange = false)
    {
        return new ProviderOperationOutcome(false, didChange, errorCode);
    }
}

public sealed class ProviderEndpointOptionViewModel
{
    public ProviderEndpointOptionViewModel(ProviderEndpointOptionDto endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        Id = endpoint.Id;
        DisplayName = endpoint.DisplayName;
        BaseUrl = endpoint.BaseUrl;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public string BaseUrl { get; }
}

public sealed class ProviderPresetOptionViewModel
{
    private readonly ProviderPresetDto _preset;

    public ProviderPresetOptionViewModel(ProviderPresetDto preset)
    {
        _preset = preset ?? throw new ArgumentNullException(nameof(preset));
    }

    internal ProviderPresetDto Preset => _preset;

    public string Id => _preset.Id;

    public string DisplayName => _preset.DisplayName;

    public string Description => _preset.Description;

    public string Category => _preset.Category;

    public string CategoryText =>
        string.IsNullOrWhiteSpace(Category) ? "供应商预设" : Category;

    public override string ToString()
    {
        return DisplayName;
    }
}

public sealed class ProviderProtocolOptionViewModel
{
    public ProviderProtocolOptionViewModel(
        ProviderProtocol value,
        string displayName)
    {
        Value = value;
        DisplayName = displayName;
    }

    public ProviderProtocol Value { get; }

    public string DisplayName { get; }
}

public sealed class ProviderAuthSchemeOptionViewModel
{
    public ProviderAuthSchemeOptionViewModel(
        ProviderAuthScheme value,
        string displayName)
    {
        Value = value;
        DisplayName = displayName;
    }

    public ProviderAuthScheme Value { get; }

    public string DisplayName { get; }
}

public sealed class ModelReasoningCapabilityOptionViewModel
{
    public ModelReasoningCapabilityOptionViewModel(
        ModelReasoningCapability value,
        string displayName,
        string description)
    {
        Value = value;
        DisplayName = displayName;
        Description = description;
    }

    public ModelReasoningCapability Value { get; }

    public string DisplayName { get; }

    public string Description { get; }

    public override string ToString()
    {
        return DisplayName;
    }
}

public sealed class ReasoningEffortOptionViewModel
{
    public ReasoningEffortOptionViewModel(
        ReasoningEffort value,
        string displayName)
    {
        Value = value;
        DisplayName = displayName;
    }

    public ReasoningEffort Value { get; }

    public string DisplayName { get; }

    public override string ToString()
    {
        return DisplayName;
    }
}

public sealed class ProviderModelDraftViewModel : INotifyPropertyChanged
{
    private readonly IReadOnlyList<ModelReasoningCapabilityOptionViewModel>
        _reasoningCapabilityOptions;
    private readonly IReadOnlyList<ReasoningEffortOptionViewModel>
        _reasoningEffortOptions;
    private string _modelId;
    private string _displayName;
    private string _contextWindowTokensText;
    private string _maxOutputTokensText;
    private ModelReasoningCapabilityOptionViewModel
        _selectedReasoningCapability;
    private ReasoningEffortOptionViewModel _selectedReasoningEffort;
    private bool _defaultThinkingEnabled;
    private string? _modelIdError;
    private string? _displayNameError;
    private string? _contextWindowError;
    private string? _maxOutputError;
    private string? _reasoningCapabilityError;
    private string? _reasoningEffortError;
    private string? _reasoningDefaultsError;
    private readonly ProviderModelVerificationDto? _persistedVerification;
    private ProviderModelVerificationDto? _temporaryVerification;
    private bool _isVerificationBatchInProgress;
    private bool _isCurrentVerificationModel;
    private bool _isVerificationMasked;

    public ProviderModelDraftViewModel(
        string editorKey,
        IReadOnlyList<ModelReasoningCapabilityOptionViewModel>
            reasoningCapabilityOptions,
        IReadOnlyList<ReasoningEffortOptionViewModel>
            reasoningEffortOptions,
        ProviderModelDto? model = null)
    {
        if (string.IsNullOrWhiteSpace(editorKey))
        {
            throw new ArgumentException(
                "Editor key is required.",
                nameof(editorKey));
        }

        EditorKey = editorKey;
        _reasoningCapabilityOptions = reasoningCapabilityOptions
            ?? throw new ArgumentNullException(
                nameof(reasoningCapabilityOptions));
        _reasoningEffortOptions = reasoningEffortOptions
            ?? throw new ArgumentNullException(nameof(reasoningEffortOptions));

        if (_reasoningCapabilityOptions.Count == 0 ||
            _reasoningEffortOptions.Count == 0)
        {
            throw new ArgumentException(
                "Model option collections must not be empty.");
        }

        _modelId = model?.ModelId ?? string.Empty;
        _displayName = model?.DisplayName ?? string.Empty;
        _contextWindowTokensText =
            model?.ContextWindowTokens?.ToString(
                CultureInfo.InvariantCulture) ??
            string.Empty;
        _maxOutputTokensText =
            model?.MaxOutputTokens?.ToString(
                CultureInfo.InvariantCulture) ??
            string.Empty;
        _selectedReasoningCapability =
            _reasoningCapabilityOptions.FirstOrDefault(
                option =>
                    option.Value ==
                    (model?.ReasoningCapability ??
                     ModelReasoningCapability.Inherit)) ??
            _reasoningCapabilityOptions[0];
        _selectedReasoningEffort =
            _reasoningEffortOptions.FirstOrDefault(
                option =>
                    option.Value ==
                    (model?.DefaultReasoningEffort ??
                     ReasoningEffort.ProviderDefault)) ??
            _reasoningEffortOptions[0];
        _defaultThinkingEnabled =
            model?.DefaultThinkingEnabled == true;
        _persistedVerification = model?.Verification;

        NormalizeReasoningDefaults();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? DraftChanged;

    public string EditorKey { get; }

    public IReadOnlyList<ModelReasoningCapabilityOptionViewModel>
        ReasoningCapabilityOptions => _reasoningCapabilityOptions;

    public IReadOnlyList<ReasoningEffortOptionViewModel>
        ReasoningEffortOptions => _reasoningEffortOptions;

    public string ModelId
    {
        get => _modelId;
        set
        {
            if (SetProperty(ref _modelId, value ?? string.Empty))
            {
                ModelIdError = null;
                OnPropertyChanged(nameof(CardTitle));
                OnPropertyChanged(nameof(PickerLabel));
                OnPropertyChanged(nameof(AutomationName));
                NotifyDraftChanged();
            }
        }
    }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (SetProperty(ref _displayName, value ?? string.Empty))
            {
                DisplayNameError = null;
                OnPropertyChanged(nameof(CardTitle));
                OnPropertyChanged(nameof(PickerLabel));
                OnPropertyChanged(nameof(AutomationName));
                NotifyDraftChanged();
            }
        }
    }

    public string ContextWindowTokensText
    {
        get => _contextWindowTokensText;
        set
        {
            if (SetProperty(
                    ref _contextWindowTokensText,
                    value ?? string.Empty))
            {
                ContextWindowError = null;
                MaxOutputError = null;
                NotifyDraftChanged();
            }
        }
    }

    public string MaxOutputTokensText
    {
        get => _maxOutputTokensText;
        set
        {
            if (SetProperty(
                    ref _maxOutputTokensText,
                    value ?? string.Empty))
            {
                MaxOutputError = null;
                NotifyDraftChanged();
            }
        }
    }

    public ModelReasoningCapabilityOptionViewModel
        SelectedReasoningCapability
    {
        get => _selectedReasoningCapability;
        set
        {
            if (value is null ||
                !SetProperty(
                    ref _selectedReasoningCapability,
                    value))
            {
                return;
            }

            ReasoningCapabilityError = null;
            ReasoningDefaultsError = null;
            NormalizeReasoningDefaults();
            OnPropertyChanged(nameof(ShowThinkingToggle));
            OnPropertyChanged(nameof(ShowReasoningEffort));
            OnPropertyChanged(nameof(ReasoningDescription));
            NotifyDraftChanged();
        }
    }

    public ReasoningEffortOptionViewModel SelectedReasoningEffort
    {
        get => _selectedReasoningEffort;
        set
        {
            if (value is null ||
                !SetProperty(ref _selectedReasoningEffort, value))
            {
                return;
            }

            ReasoningEffortError = null;
            ReasoningDefaultsError = null;
            NotifyDraftChanged();
        }
    }

    public bool DefaultThinkingEnabled
    {
        get => _defaultThinkingEnabled;
        set
        {
            if (SetProperty(ref _defaultThinkingEnabled, value))
            {
                ReasoningDefaultsError = null;
                NormalizeReasoningDefaults();
                OnPropertyChanged(nameof(ShowReasoningEffort));
                NotifyDraftChanged();
            }
        }
    }

    public string? ModelIdError
    {
        get => _modelIdError;
        private set => SetProperty(ref _modelIdError, value);
    }

    public string? DisplayNameError
    {
        get => _displayNameError;
        private set => SetProperty(ref _displayNameError, value);
    }

    public string? ContextWindowError
    {
        get => _contextWindowError;
        private set => SetProperty(ref _contextWindowError, value);
    }

    public string? MaxOutputError
    {
        get => _maxOutputError;
        private set => SetProperty(ref _maxOutputError, value);
    }

    public string? ReasoningCapabilityError
    {
        get => _reasoningCapabilityError;
        private set => SetProperty(ref _reasoningCapabilityError, value);
    }

    public string? ReasoningEffortError
    {
        get => _reasoningEffortError;
        private set => SetProperty(ref _reasoningEffortError, value);
    }

    public string? ReasoningDefaultsError
    {
        get => _reasoningDefaultsError;
        private set => SetProperty(ref _reasoningDefaultsError, value);
    }

    public bool ShowThinkingToggle =>
        SelectedReasoningCapability.Value is
            ModelReasoningCapability.Toggle or
            ModelReasoningCapability.Effort;

    public bool ShowReasoningEffort =>
        SelectedReasoningCapability.Value ==
            ModelReasoningCapability.Effort &&
        DefaultThinkingEnabled;

    public string ReasoningDescription =>
        SelectedReasoningCapability.Description;

    public string CardTitle
    {
        get
        {
            string displayName = DisplayName.Trim();

            if (displayName.Length > 0)
            {
                return displayName;
            }

            string modelId = ModelId.Trim();
            return modelId.Length > 0 ? modelId : "新模型";
        }
    }

    public string PickerLabel
    {
        get
        {
            string modelId = ModelId.Trim();
            string displayName = DisplayName.Trim();

            if (modelId.Length == 0)
            {
                return displayName.Length == 0
                    ? "未命名模型"
                    : $"{displayName}（未填写模型 ID）";
            }

            return displayName.Length == 0
                ? modelId
                : $"{displayName} · {modelId}";
        }
    }

    public string AutomationName =>
        $"{CardTitle}，模型配置，推理能力" +
        $"{SelectedReasoningCapability.DisplayName}，{VerificationStatusText}";

    public string VerificationStatusText
    {
        get
        {
            if (_isVerificationMasked)
            {
                return "有未保存更改 · 保存后需重新测试";
            }

            if (_isCurrentVerificationModel)
            {
                return "正在验证";
            }

            if (_temporaryVerification is not null)
            {
                return "本轮临时 · " +
                    ProviderModelVerificationPresentation.GetStatusText(
                        _temporaryVerification);
            }

            if (_isVerificationBatchInProgress)
            {
                return "等待本轮验证";
            }

            return ProviderModelVerificationPresentation.GetStatusText(
                _persistedVerification);
        }
    }

    public string VerificationDetailText
    {
        get
        {
            if (_isVerificationMasked)
            {
                return "历史验证状态已遮蔽；保存当前更改后重新测试。";
            }

            if (_isCurrentVerificationModel)
            {
                return "正在发送当前模型的极小真实请求。";
            }

            if (_temporaryVerification is not null)
            {
                return ProviderModelVerificationPresentation.GetDetailText(
                        _temporaryVerification) +
                    " · 完整批次持久化前不会生效";
            }

            if (_isVerificationBatchInProgress)
            {
                return "尚未轮到此模型；批次按保存顺序串行执行。";
            }

            return ProviderModelVerificationPresentation.GetDetailText(
                _persistedVerification);
        }
    }

    public string VerificationAutomationName =>
        $"{PickerLabel}，{VerificationStatusText}，{VerificationDetailText}";

    public double VerificationSuccessOpacity =>
        GetPersistedVerificationTone() == ProviderVerificationTone.Success
            ? 1d
            : 0d;

    public double VerificationWarningOpacity =>
        GetPersistedVerificationTone() == ProviderVerificationTone.Warning
            ? 1d
            : 0d;

    public double VerificationErrorOpacity =>
        GetPersistedVerificationTone() == ProviderVerificationTone.Error
            ? 1d
            : 0d;

    public string ContainerAutomationId =>
        $"Settings.Provider.Model.{EditorKey}";

    public string ModelIdAutomationId =>
        $"{ContainerAutomationId}.Id";

    public string DisplayNameAutomationId =>
        $"{ContainerAutomationId}.DisplayName";

    public string ContextWindowAutomationId =>
        $"{ContainerAutomationId}.ContextWindow";

    public string MaxOutputAutomationId =>
        $"{ContainerAutomationId}.MaxOutput";

    public string ReasoningCapabilityAutomationId =>
        $"{ContainerAutomationId}.ReasoningCapability";

    public string ThinkingAutomationId =>
        $"{ContainerAutomationId}.Thinking";

    public string ReasoningEffortAutomationId =>
        $"{ContainerAutomationId}.ReasoningEffort";

    public string RemoveAutomationId =>
        $"{ContainerAutomationId}.Remove";

    public bool HasErrors =>
        !string.IsNullOrWhiteSpace(ModelIdError) ||
        !string.IsNullOrWhiteSpace(DisplayNameError) ||
        !string.IsNullOrWhiteSpace(ContextWindowError) ||
        !string.IsNullOrWhiteSpace(MaxOutputError) ||
        !string.IsNullOrWhiteSpace(ReasoningCapabilityError) ||
        !string.IsNullOrWhiteSpace(ReasoningEffortError) ||
        !string.IsNullOrWhiteSpace(ReasoningDefaultsError);

    internal bool TryBuildCommand(
        out SaveProviderModelCommand? command)
    {
        ClearErrors();
        bool isValid = true;
        string modelId = ModelId.Trim();
        string displayName = DisplayName.Trim();

        if (modelId.Length == 0 ||
            modelId.Length > ProviderRules.MaxModelIdLength ||
            modelId.Contains('\r') ||
            modelId.Contains('\n'))
        {
            ModelIdError =
                $"请输入 1–{ProviderRules.MaxModelIdLength} 个字符的模型标识，且不能换行。";
            isValid = false;
        }

        if (displayName.Length >
                ProviderRules.MaxModelDisplayNameLength ||
            displayName.Contains('\r') ||
            displayName.Contains('\n'))
        {
            DisplayNameError =
                $"显示名称不能超过 {ProviderRules.MaxModelDisplayNameLength} 个字符，也不能换行。";
            isValid = false;
        }

        bool contextValid = TryReadOptionalPositiveInteger(
            ContextWindowTokensText,
            out int? contextWindowTokens);

        if (!contextValid)
        {
            ContextWindowError =
                "上下文窗口必须留空，或填写大于 0 的整数。";
            isValid = false;
        }

        bool maxOutputValid = TryReadOptionalPositiveInteger(
            MaxOutputTokensText,
            out int? maxOutputTokens);

        if (!maxOutputValid)
        {
            MaxOutputError =
                "最大输出必须留空，或填写大于 0 的整数。";
            isValid = false;
        }
        else if (contextValid &&
                 contextWindowTokens is int context &&
                 maxOutputTokens is int output &&
                 output > context)
        {
            MaxOutputError = "最大输出不能大于上下文窗口。";
            isValid = false;
        }

        ModelReasoningCapability reasoningCapability =
            SelectedReasoningCapability.Value;
        bool defaultThinkingEnabled = false;
        ReasoningEffort defaultReasoningEffort =
            ReasoningEffort.ProviderDefault;

        switch (reasoningCapability)
        {
            case ModelReasoningCapability.Inherit:
            case ModelReasoningCapability.Unsupported:
                break;
            case ModelReasoningCapability.Toggle:
                defaultThinkingEnabled = DefaultThinkingEnabled;
                break;
            case ModelReasoningCapability.Effort:
                defaultThinkingEnabled = DefaultThinkingEnabled;
                defaultReasoningEffort = defaultThinkingEnabled
                    ? SelectedReasoningEffort.Value
                    : ReasoningEffort.ProviderDefault;
                break;
            default:
                ReasoningCapabilityError = "请选择有效的推理能力。";
                isValid = false;
                break;
        }

        if (!Enum.IsDefined(
                typeof(ReasoningEffort),
                defaultReasoningEffort))
        {
            ReasoningEffortError = "请选择有效的思考强度。";
            isValid = false;
        }

        if (!isValid)
        {
            OnPropertyChanged(nameof(HasErrors));
            command = null;
            return false;
        }

        command = new SaveProviderModelCommand(
            modelId,
            displayName.Length == 0 ? null : displayName,
            contextWindowTokens,
            maxOutputTokens,
            reasoningCapability,
            defaultThinkingEnabled,
            defaultReasoningEffort);
        OnPropertyChanged(nameof(HasErrors));
        return true;
    }

    internal void SetDuplicateModelIdError()
    {
        ModelIdError = "模型 ID 与列表中的其他模型重复。";
        OnPropertyChanged(nameof(HasErrors));
    }

    internal void ClearErrors()
    {
        ModelIdError = null;
        DisplayNameError = null;
        ContextWindowError = null;
        MaxOutputError = null;
        ReasoningCapabilityError = null;
        ReasoningEffortError = null;
        ReasoningDefaultsError = null;
        OnPropertyChanged(nameof(HasErrors));
    }

    internal void BeginVerificationBatch()
    {
        _temporaryVerification = null;
        _isVerificationBatchInProgress = true;
        _isCurrentVerificationModel = false;
        NotifyVerificationPresentationChanged();
    }

    internal void SetCurrentVerificationModel(bool value)
    {
        if (_isCurrentVerificationModel == value)
        {
            return;
        }

        _isCurrentVerificationModel = value;
        NotifyVerificationPresentationChanged();
    }

    internal void SetTemporaryVerification(
        ProviderModelVerificationDto verification)
    {
        _temporaryVerification = verification
            ?? throw new ArgumentNullException(nameof(verification));
        _isCurrentVerificationModel = false;
        NotifyVerificationPresentationChanged();
    }

    internal void EndVerificationBatch()
    {
        if (!_isVerificationBatchInProgress &&
            !_isCurrentVerificationModel &&
            _temporaryVerification is null)
        {
            return;
        }

        _temporaryVerification = null;
        _isVerificationBatchInProgress = false;
        _isCurrentVerificationModel = false;
        NotifyVerificationPresentationChanged();
    }

    internal void SetVerificationMasked(bool value)
    {
        if (_isVerificationMasked == value)
        {
            return;
        }

        _isVerificationMasked = value;
        NotifyVerificationPresentationChanged();
    }

    private ProviderVerificationTone GetPersistedVerificationTone()
    {
        if (_isVerificationMasked || _isVerificationBatchInProgress)
        {
            return ProviderVerificationTone.Neutral;
        }

        return ProviderModelVerificationPresentation.GetTone(
            _persistedVerification);
    }

    private void NotifyVerificationPresentationChanged()
    {
        OnPropertyChanged(nameof(VerificationStatusText));
        OnPropertyChanged(nameof(VerificationDetailText));
        OnPropertyChanged(nameof(VerificationAutomationName));
        OnPropertyChanged(nameof(VerificationSuccessOpacity));
        OnPropertyChanged(nameof(VerificationWarningOpacity));
        OnPropertyChanged(nameof(VerificationErrorOpacity));
        OnPropertyChanged(nameof(AutomationName));
    }

    private void NormalizeReasoningDefaults()
    {
        if (!ShowThinkingToggle)
        {
            SetProperty(ref _defaultThinkingEnabled, false);
            OnPropertyChanged(nameof(DefaultThinkingEnabled));
        }

        if (!ShowReasoningEffort)
        {
            ReasoningEffortOptionViewModel providerDefault =
                _reasoningEffortOptions.FirstOrDefault(
                    option =>
                        option.Value ==
                        ReasoningEffort.ProviderDefault) ??
                _reasoningEffortOptions[0];

            SetProperty(
                ref _selectedReasoningEffort,
                providerDefault);
            OnPropertyChanged(nameof(SelectedReasoningEffort));
        }
    }

    private static bool TryReadOptionalPositiveInteger(
        string value,
        out int? result)
    {
        string normalized = value.Trim();

        if (normalized.Length == 0)
        {
            result = null;
            return true;
        }

        if (int.TryParse(
                normalized,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int parsed) &&
            parsed > 0)
        {
            result = parsed;
            return true;
        }

        result = null;
        return false;
    }

    private bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void NotifyDraftChanged()
    {
        OnPropertyChanged(nameof(HasErrors));
        DraftChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}

internal enum ProviderVerificationTone
{
    Neutral,
    Success,
    Warning,
    Error
}

internal static class ProviderModelVerificationPresentation
{
    public static string GetStatusText(
        ProviderModelVerificationDto? verification)
    {
        return verification?.Outcome switch
        {
            null => "状态不可用",
            ProviderVerificationOutcome.Unverified => "尚未验证",
            ProviderVerificationOutcome.Succeeded => "连接可用",
            ProviderVerificationOutcome.CredentialsUnavailable => "缺少凭据",
            ProviderVerificationOutcome.AuthenticationFailed => "认证失败",
            ProviderVerificationOutcome.PermissionDenied => "权限不足",
            ProviderVerificationOutcome.EndpointOrModelNotFound =>
                "端点或模型不存在",
            ProviderVerificationOutcome.RateLimitedOrQuotaExceeded =>
                "已限流或额度不足",
            ProviderVerificationOutcome.TimedOut => "连接超时",
            ProviderVerificationOutcome.NetworkUnavailable => "网络不可用",
            ProviderVerificationOutcome.InvalidEndpoint => "端点无效",
            ProviderVerificationOutcome.RequestRejected => "请求被拒绝",
            ProviderVerificationOutcome.ServiceUnavailable => "服务不可用",
            ProviderVerificationOutcome.InvalidSuccessPayload => "响应无效",
            ProviderVerificationOutcome.ContentBlocked => "内容被拦截",
            ProviderVerificationOutcome.RemoteRequestFailed =>
                "远程请求失败",
            _ => "验证状态未知"
        };
    }

    public static ProviderVerificationTone GetTone(
        ProviderModelVerificationDto? verification)
    {
        return verification?.Outcome switch
        {
            ProviderVerificationOutcome.Succeeded =>
                ProviderVerificationTone.Success,
            ProviderVerificationOutcome.RateLimitedOrQuotaExceeded or
            ProviderVerificationOutcome.TimedOut or
            ProviderVerificationOutcome.NetworkUnavailable or
            ProviderVerificationOutcome.ServiceUnavailable or
            ProviderVerificationOutcome.RemoteRequestFailed =>
                ProviderVerificationTone.Warning,
            ProviderVerificationOutcome.CredentialsUnavailable or
            ProviderVerificationOutcome.AuthenticationFailed or
            ProviderVerificationOutcome.PermissionDenied or
            ProviderVerificationOutcome.EndpointOrModelNotFound or
            ProviderVerificationOutcome.InvalidEndpoint or
            ProviderVerificationOutcome.RequestRejected or
            ProviderVerificationOutcome.InvalidSuccessPayload or
            ProviderVerificationOutcome.ContentBlocked =>
                ProviderVerificationTone.Error,
            _ => ProviderVerificationTone.Neutral
        };
    }

    public static string GetDetailText(
        ProviderModelVerificationDto? verification)
    {
        if (verification is null ||
            verification.Outcome == ProviderVerificationOutcome.Unverified)
        {
            return "尚无持久化验证记录";
        }

        List<string> details = new();

        if (verification.LatencyMilliseconds is int latency && latency >= 0)
        {
            details.Add(
                $"{latency.ToString("N0", CultureInfo.CurrentCulture)} ms");
        }

        if (verification.CheckedAtUtc is DateTimeOffset checkedAt)
        {
            details.Add(
                checkedAt.ToLocalTime().ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.CurrentCulture));
        }

        return details.Count > 0
            ? string.Join(" · ", details)
            : "已完成验证，暂无延迟或时间数据";
    }
}

internal static class ProviderVerificationPresentation
{
    public static bool HasResult(ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return verification.Outcome !=
            ProviderVerificationAggregateOutcome.Unverified;
    }

    public static string GetStatusText(
        ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return verification.Outcome switch
        {
            ProviderVerificationAggregateOutcome.Unverified =>
                "尚未验证",
            ProviderVerificationAggregateOutcome.Incomplete =>
                $"验证未完整 {verification.AttemptedModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.AllSucceeded
                when !verification.IsWorkbenchSupported =>
                $"全部可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount} · 工作台暂不支持",
            ProviderVerificationAggregateOutcome.AllSucceeded =>
                $"全部可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                $"部分可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.AllFailed =>
                $"验证未通过 0/{verification.TotalModelCount}",
            _ => "验证状态未知"
        };
    }

    public static string GetTitle(ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return verification.Outcome switch
        {
            ProviderVerificationAggregateOutcome.Unverified =>
                "尚未验证模型连接",
            ProviderVerificationAggregateOutcome.Incomplete =>
                "上次验证不完整",
            ProviderVerificationAggregateOutcome.AllSucceeded
                when !verification.IsWorkbenchSupported =>
                "全部模型可用 · 工作台暂不支持",
            ProviderVerificationAggregateOutcome.AllSucceeded =>
                "全部模型可用",
            ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                $"部分可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.AllFailed =>
                "没有模型通过验证",
            _ => "连接验证未完成"
        };
    }

    public static string GetMessage(
        ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return verification.Outcome switch
        {
            ProviderVerificationAggregateOutcome.Unverified =>
                "尚未发送真实请求。确认已保存配置后，可逐个验证全部模型。",
            ProviderVerificationAggregateOutcome.Incomplete =>
                $"上次只完成 {verification.AttemptedModelCount}/" +
                $"{verification.TotalModelCount} 个模型，结果保持中性；请重新验证完整批次。",
            ProviderVerificationAggregateOutcome.AllSucceeded
                when !verification.IsWorkbenchSupported =>
                $"已验证全部 {verification.TotalModelCount} 个模型可用，但当前协议尚不能用于工作台内容生成。",
            ProviderVerificationAggregateOutcome.AllSucceeded =>
                $"已串行验证全部 {verification.TotalModelCount} 个模型，每个模型最多发送一次极小真实请求。",
            ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                $"已验证 {verification.TotalModelCount} 个模型，其中 {verification.SucceededModelCount} 个可用；请查看逐模型状态。",
            ProviderVerificationAggregateOutcome.AllFailed =>
                $"已尝试 {verification.AttemptedModelCount}/" +
                $"{verification.TotalModelCount} 个模型，没有模型通过验证；请查看逐模型状态。",
            _ => "无法识别连接验证结果。请检查配置后重新测试。"
        };
    }
}

public sealed class ProviderListItemViewModel : INotifyPropertyChanged
{
    private readonly ProviderProfileDto _profile;
    private bool _hasUnsavedDraftChanges;
    private bool _isVerificationInProgress;

    public ProviderListItemViewModel(
        ProviderProfileDto profile,
        string presetDisplayName)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        PresetDisplayName = presetDisplayName;
    }

    internal ProviderProfileDto Profile => _profile;

    public Guid Id => _profile.Id;

    public string DisplayName => _profile.DisplayName;

    public string PresetDisplayName { get; }

    public string DefaultModelText =>
        string.IsNullOrWhiteSpace(_profile.DefaultModelId)
            ? "未设置默认模型"
            : _profile.DefaultModelId;

    public string EnabledText => _profile.IsEnabled ? "已启用" : "已停用";

    public string DefaultText =>
        _profile.IsDefault ? "默认供应商" : "非默认";

    public string ApiKeyText =>
        _profile.HasApiKey ? "密钥已保存" : "未保存密钥";

    public string StatusSummaryText =>
        $"{EnabledText} · {DefaultText} · {ApiKeyText}";

    public string SaveStateText =>
        _hasUnsavedDraftChanges
            ? "有未保存更改 · 保存后需重新测试"
            : _isVerificationInProgress
                ? "正在验证 · 完整批次完成后更新"
                : $"已保存 · {ProviderVerificationPresentation.GetStatusText(_profile.Verification)}";

    public bool IsConnectionAvailable =>
        !_hasUnsavedDraftChanges &&
        !_isVerificationInProgress &&
        _profile.Verification.IsConnectionAvailable;

    public bool IsConnectionPartiallyAvailable =>
        !_hasUnsavedDraftChanges &&
        !_isVerificationInProgress &&
        _profile.Verification.Outcome ==
            ProviderVerificationAggregateOutcome.PartiallySucceeded;

    public bool IsConnectionUnavailable =>
        !IsConnectionAvailable && !IsConnectionPartiallyAvailable;

    public double ConnectionAvailableOpacity =>
        IsConnectionAvailable ? 1d : 0d;

    public double ConnectionWarningOpacity =>
        IsConnectionPartiallyAvailable ? 1d : 0d;

    public string AutomationName =>
        $"{DisplayName}，{PresetDisplayName}，{DefaultModelText}，" +
        $"{EnabledText}，{DefaultText}，{ApiKeyText}，{SaveStateText}";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetHasUnsavedDraftChanges(bool value)
    {
        if (_hasUnsavedDraftChanges == value)
        {
            return;
        }

        _hasUnsavedDraftChanges = value;
        OnPropertyChanged(nameof(IsConnectionAvailable));
        OnPropertyChanged(nameof(IsConnectionPartiallyAvailable));
        OnPropertyChanged(nameof(IsConnectionUnavailable));
        OnPropertyChanged(nameof(ConnectionAvailableOpacity));
        OnPropertyChanged(nameof(ConnectionWarningOpacity));
        OnPropertyChanged(nameof(SaveStateText));
        OnPropertyChanged(nameof(AutomationName));
    }

    internal void SetIsVerificationInProgress(bool value)
    {
        if (_isVerificationInProgress == value)
        {
            return;
        }

        _isVerificationInProgress = value;
        OnPropertyChanged(nameof(IsConnectionAvailable));
        OnPropertyChanged(nameof(IsConnectionPartiallyAvailable));
        OnPropertyChanged(nameof(IsConnectionUnavailable));
        OnPropertyChanged(nameof(ConnectionAvailableOpacity));
        OnPropertyChanged(nameof(ConnectionWarningOpacity));
        OnPropertyChanged(nameof(SaveStateText));
        OnPropertyChanged(nameof(AutomationName));
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class SettingsViewModel : INotifyPropertyChanged
{
    private sealed record ValidatedDraft(
        IReadOnlyList<SaveProviderModelCommand> Models,
        IReadOnlyDictionary<string, string> CustomHeaders,
        int TimeoutSeconds,
        int RetryCount);

    private readonly IProviderSettingsService _settingsService;
    private readonly Dictionary<string, ProviderPresetDto> _presetsById =
        new(StringComparer.Ordinal);
    private readonly List<ProviderProfileDto> _profiles = new();

    private bool _isLoading;
    private bool _isSaving;
    private bool _isDeleting;
    private bool _isVerifying;
    private bool _isPopulatingDraft;
    private bool _hasUnsavedChanges;
    private CancellationTokenSource? _verificationCancellation;
    private long _verificationIntentVersion;
    private long _activeVerificationVersion;
    private ProviderVerificationProgressStage? _verificationProgressStage;
    private int _verificationCompletedModelCount;
    private int _verificationTotalModelCount;
    private string? _verificationCurrentModelId;
    private ProviderEditorMode _editorMode;
    private ProviderListItemViewModel? _selectedProvider;
    private ProviderPresetOptionViewModel? _selectedPreset;
    private ProviderEndpointOptionViewModel? _selectedEndpoint;
    private ProviderProtocolOptionViewModel? _selectedProtocol;
    private ProviderAuthSchemeOptionViewModel? _selectedAuthScheme;
    private ProviderModelDraftViewModel? _selectedDefaultModel;
    private Guid? _editingId;
    private int _nextModelEditorKey = 1;
    private string _displayName = string.Empty;
    private string _baseUrl = string.Empty;
    private string _apiKeyHeaderName = string.Empty;
    private string _defaultModelId = string.Empty;
    private string _customHeadersText = string.Empty;
    private double _timeoutSeconds = ProviderRules.DefaultTimeoutSeconds;
    private double _retryCount = ProviderRules.MinRetryCount;
    private bool _isEnabled = true;
    private bool _makeDefault;
    private bool _hasStoredApiKey;
    private SecretChangeMode _secretChange = SecretChangeMode.Keep;
    private SettingsFeedbackKind _feedbackKind;
    private string _feedbackTitle = string.Empty;
    private string _feedbackMessage = string.Empty;
    private string? _presetError;
    private string? _displayNameError;
    private string? _baseUrlError;
    private string? _authSchemeError;
    private string? _authHeaderError;
    private string? _apiKeyError;
    private string? _modelsError;
    private string? _defaultModelError;
    private string? _headersError;
    private string? _timeoutError;
    private string? _retriesError;

    public SettingsViewModel(IProviderSettingsService settingsService)
    {
        _settingsService = settingsService
            ?? throw new ArgumentNullException(nameof(settingsService));

        ProtocolOptions = new ReadOnlyCollection<ProviderProtocolOptionViewModel>(
            new[]
            {
                new ProviderProtocolOptionViewModel(
                    ProviderProtocol.OpenAICompatible,
                    "OpenAI 兼容"),
                new ProviderProtocolOptionViewModel(
                    ProviderProtocol.AnthropicMessages,
                    "Anthropic Messages"),
                new ProviderProtocolOptionViewModel(
                    ProviderProtocol.GeminiNative,
                    "Gemini Native"),
                new ProviderProtocolOptionViewModel(
                    ProviderProtocol.AzureOpenAI,
                    "Azure OpenAI"),
                new ProviderProtocolOptionViewModel(
                    ProviderProtocol.OllamaNative,
                    "Ollama Native")
            });

        AuthSchemeOptions =
            new ReadOnlyCollection<ProviderAuthSchemeOptionViewModel>(
                new[]
                {
                    new ProviderAuthSchemeOptionViewModel(
                        ProviderAuthScheme.None,
                        "无需认证"),
                    new ProviderAuthSchemeOptionViewModel(
                        ProviderAuthScheme.Bearer,
                        "Bearer Token"),
                    new ProviderAuthSchemeOptionViewModel(
                        ProviderAuthScheme.ApiKeyHeader,
                        "自定义 API Key Header")
                });

        ReasoningCapabilityOptions =
            new ReadOnlyCollection<
                ModelReasoningCapabilityOptionViewModel>(
                new[]
                {
                    new ModelReasoningCapabilityOptionViewModel(
                        ModelReasoningCapability.Inherit,
                        "跟随供应商",
                        "未声明模型级能力；后续调用按供应商默认行为处理。"),
                    new ModelReasoningCapabilityOptionViewModel(
                        ModelReasoningCapability.Unsupported,
                        "不支持推理",
                        "此模型不显示默认思考开关或思考强度。"),
                    new ModelReasoningCapabilityOptionViewModel(
                        ModelReasoningCapability.Toggle,
                        "思考开关",
                        "使用开关记录此模型是否默认启用思考。"),
                    new ModelReasoningCapabilityOptionViewModel(
                        ModelReasoningCapability.Effort,
                        "思考强度",
                        "为支持的模型记录默认思考强度。")
                });

        ReasoningEffortOptions =
            new ReadOnlyCollection<ReasoningEffortOptionViewModel>(
                new[]
                {
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.ProviderDefault,
                        "供应商默认"),
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.Minimal,
                        "最小"),
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.Low,
                        "低"),
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.Medium,
                        "中"),
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.High,
                        "高"),
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.XHigh,
                        "极高"),
                    new ReasoningEffortOptionViewModel(
                        ReasoningEffort.Max,
                        "最大")
                });
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ProviderListItemViewModel> Providers { get; } =
        new();

    public ObservableCollection<ProviderPresetOptionViewModel> Presets { get; } =
        new();

    public ObservableCollection<ProviderEndpointOptionViewModel>
        EndpointOptions { get; } = new();

    public ObservableCollection<ProviderModelDraftViewModel> Models
    {
        get;
    } = new();

    public IReadOnlyList<ProviderProtocolOptionViewModel> ProtocolOptions
    {
        get;
    }

    public IReadOnlyList<ProviderAuthSchemeOptionViewModel> AuthSchemeOptions
    {
        get;
    }

    public IReadOnlyList<ModelReasoningCapabilityOptionViewModel>
        ReasoningCapabilityOptions
    {
        get;
    }

    public IReadOnlyList<ReasoningEffortOptionViewModel>
        ReasoningEffortOptions
    {
        get;
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                NotifyBusyStateChanged();
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                NotifyBusyStateChanged();
            }
        }
    }

    public bool IsDeleting
    {
        get => _isDeleting;
        private set
        {
            if (SetProperty(ref _isDeleting, value))
            {
                NotifyBusyStateChanged();
            }
        }
    }

    public bool IsVerifying
    {
        get => _isVerifying;
        private set
        {
            if (SetProperty(ref _isVerifying, value))
            {
                RefreshProviderListItemDraftState(_editingId);
                OnPropertyChanged(nameof(CanCancelVerification));
                NotifyBusyStateChanged();
            }
        }
    }

    public bool IsBusy =>
        IsLoading || IsSaving || IsDeleting || IsVerifying;

    public bool IsNotBusy => !IsBusy;

    public bool IsMutating => IsSaving || IsDeleting || IsVerifying;

    public bool HasProviders => Providers.Count > 0;

    public bool HasNoProviders => !HasProviders;

    public bool HasPresets => Presets.Count > 0;

    public bool HasModels => Models.Count > 0;

    public string ModelsCountText =>
        Models.Count == 1 ? "1 个模型" : $"{Models.Count} 个模型";

    public bool CanAddModel =>
        CanEditFields && Models.Count < ProviderRules.MaxModelCount;

    public bool IsEditorOpen => EditorMode != ProviderEditorMode.None;

    public bool HasUnsavedChanges =>
        IsEditorOpen && _hasUnsavedChanges;

    public bool IsCreating => EditorMode == ProviderEditorMode.Create;

    public bool IsEditing => EditorMode == ProviderEditorMode.Edit;

    public bool CanStartAdd => IsNotBusy && HasPresets;

    public bool CanEditFields =>
        IsNotBusy &&
        IsEditorOpen &&
        SelectedPreset is not null;

    public bool CanChangePreset => IsNotBusy && IsCreating;
    public bool CanChangeAuthScheme =>
        IsNotBusy &&
        SelectedPreset?.Preset.BaseUrlMode == ProviderBaseUrlMode.Custom;


    public bool CanSave => CanEditFields;

    public bool CanDelete => IsNotBusy && IsEditing;

    public bool CanVerifyConnection =>
        IsNotBusy &&
        IsEditing &&
        _editingId is not null &&
        !HasUnsavedChanges;

    public bool CanCancelVerification =>
        IsVerifying &&
        _verificationCancellation is
        {
            IsCancellationRequested: false
        };

    public bool CanRemoveApiKey =>
        IsNotBusy &&
        IsEditing &&
        (HasStoredApiKey || SecretChange == SecretChangeMode.Replace);

    public ProviderEditorMode EditorMode
    {
        get => _editorMode;
        private set
        {
            if (SetProperty(ref _editorMode, value))
            {
                NotifyEditorStateChanged();
            }
        }
    }

    public ProviderListItemViewModel? SelectedProvider
    {
        get => _selectedProvider;
        private set
        {
            if (SetProperty(ref _selectedProvider, value))
            {
                NotifyVerificationStateChanged();
            }
        }
    }

    public ProviderPresetOptionViewModel? SelectedPreset
    {
        get => _selectedPreset;
        private set
        {
            if (SetProperty(ref _selectedPreset, value))
            {
                OnPropertyChanged(nameof(SelectedPresetDescription));
                OnPropertyChanged(nameof(BaseUrlModeDescription));
                OnPropertyChanged(nameof(ModelReferenceLabel));
                OnPropertyChanged(nameof(IsBaseUrlReadOnly));
                OnPropertyChanged(nameof(IsApiKeyRequired));
                OnPropertyChanged(nameof(CanChangeAuthScheme));
                OnPropertyChanged(nameof(CanEditFields));
                OnPropertyChanged(nameof(CanSave));
            }
        }
    }

    public ProviderEndpointOptionViewModel? SelectedEndpoint
    {
        get => _selectedEndpoint;
        private set => SetProperty(ref _selectedEndpoint, value);
    }

    public ProviderProtocolOptionViewModel? SelectedProtocol
    {
        get => _selectedProtocol;
        private set
        {
            if (SetProperty(ref _selectedProtocol, value))
            {
                OnPropertyChanged(nameof(SelectedProtocolDisplayName));
            }
        }
    }

    public string SelectedProtocolDisplayName =>
        SelectedProtocol?.DisplayName ?? "由供应商预设决定";

    public ProviderAuthSchemeOptionViewModel? SelectedAuthScheme
    {
        get => _selectedAuthScheme;
        private set
        {
            if (SetProperty(ref _selectedAuthScheme, value))
            {
                OnPropertyChanged(nameof(ShowApiKeySection));
                OnPropertyChanged(nameof(ShowApiKeyHeader));
                OnPropertyChanged(nameof(IsApiKeyRequired));
            }
        }
    }

    public string DisplayName
    {
        get => _displayName;
        set
        {
            if (SetProperty(ref _displayName, value ?? string.Empty))
            {
                DisplayNameError = null;
                MarkDraftChanged();
            }
        }
    }

    public string BaseUrl
    {
        get => _baseUrl;
        set
        {
            if (SetProperty(ref _baseUrl, value ?? string.Empty))
            {
                BaseUrlError = null;
                MarkDraftChanged();
            }
        }
    }

    public string ApiKeyHeaderName
    {
        get => _apiKeyHeaderName;
        set
        {
            if (SetProperty(ref _apiKeyHeaderName, value ?? string.Empty))
            {
                AuthHeaderError = null;
                MarkDraftChanged();
            }
        }
    }

    public ProviderModelDraftViewModel? SelectedDefaultModel
    {
        get => _selectedDefaultModel;
        set
        {
            if (SetProperty(ref _selectedDefaultModel, value))
            {
                DefaultModelId = value?.ModelId.Trim() ?? string.Empty;
                DefaultModelError = null;
                MarkDraftChanged();
            }
        }
    }

    public string DefaultModelId
    {
        get => _defaultModelId;
        private set
        {
            if (SetProperty(ref _defaultModelId, value ?? string.Empty))
            {
                DefaultModelError = null;
            }
        }
    }

    public string CustomHeadersText
    {
        get => _customHeadersText;
        set
        {
            if (SetProperty(ref _customHeadersText, value ?? string.Empty))
            {
                HeadersError = null;
                MarkDraftChanged();
            }
        }
    }

    public double TimeoutSeconds
    {
        get => _timeoutSeconds;
        set
        {
            if (SetProperty(ref _timeoutSeconds, value))
            {
                TimeoutError = null;
                MarkDraftChanged();
            }
        }
    }

    public double RetryCount
    {
        get => _retryCount;
        set
        {
            if (SetProperty(ref _retryCount, value))
            {
                RetriesError = null;
                MarkDraftChanged();
            }
        }
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                MarkDraftChanged();
            }
        }
    }

    public bool MakeDefault
    {
        get => _makeDefault;
        set
        {
            if (SetProperty(ref _makeDefault, value))
            {
                MarkDraftChanged();
            }
        }
    }

    public bool HasStoredApiKey
    {
        get => _hasStoredApiKey;
        private set
        {
            if (SetProperty(ref _hasStoredApiKey, value))
            {
                OnPropertyChanged(nameof(ApiKeyStateText));
                OnPropertyChanged(nameof(CanRemoveApiKey));
            }
        }
    }

    public SecretChangeMode SecretChange
    {
        get => _secretChange;
        private set
        {
            if (SetProperty(ref _secretChange, value))
            {
                OnPropertyChanged(nameof(ApiKeyStateText));
                OnPropertyChanged(nameof(CanRemoveApiKey));
                MarkDraftChanged();
            }
        }
    }

    public SettingsFeedbackKind FeedbackKind
    {
        get => _feedbackKind;
        private set => SetProperty(ref _feedbackKind, value);
    }

    public string FeedbackTitle
    {
        get => _feedbackTitle;
        private set => SetProperty(ref _feedbackTitle, value);
    }

    public string FeedbackMessage
    {
        get => _feedbackMessage;
        private set => SetProperty(ref _feedbackMessage, value);
    }

    public bool HasFeedback => FeedbackKind != SettingsFeedbackKind.None;

    public string? PresetError
    {
        get => _presetError;
        private set => SetProperty(ref _presetError, value);
    }

    public string? DisplayNameError
    {
        get => _displayNameError;
        private set => SetProperty(ref _displayNameError, value);
    }

    public string? BaseUrlError
    {
        get => _baseUrlError;
        private set => SetProperty(ref _baseUrlError, value);
    }

    public string? AuthSchemeError
    {
        get => _authSchemeError;
        private set => SetProperty(ref _authSchemeError, value);
    }

    public string? AuthHeaderError
    {
        get => _authHeaderError;
        private set => SetProperty(ref _authHeaderError, value);
    }

    public string? ApiKeyError
    {
        get => _apiKeyError;
        private set => SetProperty(ref _apiKeyError, value);
    }

    public string? ModelsError
    {
        get => _modelsError;
        private set => SetProperty(ref _modelsError, value);
    }

    public string? DefaultModelError
    {
        get => _defaultModelError;
        private set => SetProperty(ref _defaultModelError, value);
    }

    public string? HeadersError
    {
        get => _headersError;
        private set => SetProperty(ref _headersError, value);
    }

    public string? TimeoutError
    {
        get => _timeoutError;
        private set => SetProperty(ref _timeoutError, value);
    }

    public string? RetriesError
    {
        get => _retriesError;
        private set => SetProperty(ref _retriesError, value);
    }

    public string EditorTitle =>
        IsCreating ? "添加供应商" : "编辑供应商";

    public string EditorDescription =>
        IsCreating
            ? "从预设开始，填写端点、模型与认证信息；保存后可单独测试连接。"
            : "更新已保存配置；连接测试只使用保存后的版本。";

    public string OnboardingTitle =>
        HasProviders ? "选择一个供应商" : "添加第一个供应商";

    public string OnboardingDescription =>
        HasProviders
            ? "从左侧列表选择配置，或添加一个新的供应商。"
            : "从预设开始配置端点、模型与凭据；保存后可显式验证真实连接。";

    public string SelectedPresetDescription =>
        SelectedPreset?.Description ?? "先选择一个供应商预设。";

    public string BaseUrlModeDescription
    {
        get
        {
            if (SelectedPreset is null)
            {
                return string.Empty;
            }

            return SelectedPreset.Preset.BaseUrlMode switch
            {
                ProviderBaseUrlMode.Fixed =>
                    "此预设使用固定端点。",
                ProviderBaseUrlMode.RegionChoice =>
                    "选择区域端点；下方会显示实际 Base URL。",
                ProviderBaseUrlMode.Template =>
                    "按服务部署填写完整 Base URL。",
                ProviderBaseUrlMode.Custom =>
                    "填写兼容服务的完整 Base URL。",
                _ => string.Empty
            };
        }
    }

    public string ModelReferenceLabel =>
        SelectedPreset?.Preset.ModelReferenceKind switch
        {
            ProviderModelReferenceKind.DeploymentName => "部署名称",
            ProviderModelReferenceKind.OllamaModelName => "Ollama 模型名",
            _ => "模型 ID"
        };

    public string ConfigurationStatusText
    {
        get
        {
            if (!IsEditorOpen)
            {
                return "配置 · 尚未选择";
            }

            if (IsCreating)
            {
                return "配置 · 尚未保存";
            }

            return _hasUnsavedChanges
                ? "配置 · 有未保存更改"
                : "配置 · 已保存";
        }
    }

    public string ConnectionStatusText
    {
        get
        {
            if (!IsEditorOpen)
            {
                return "连接 · 尚未选择";
            }

            if (IsCreating)
            {
                return "连接 · 先保存后测试";
            }

            if (_hasUnsavedChanges)
            {
                return "连接 · 有未保存更改 · 保存后需重新测试";
            }

            if (IsVerifying)
            {
                return $"连接 · 正在验证 {_verificationCompletedModelCount}/" +
                    $"{Math.Max(1, _verificationTotalModelCount)}";
            }

            ProviderVerificationSummaryDto? verification =
                GetEditingProfile()?.Verification;

            return verification is null
                ? "连接 · 状态不可用"
                : $"连接 · {ProviderVerificationPresentation.GetStatusText(verification)}";
        }
    }

    public bool IsConnectionAvailable =>
        IsEditing &&
        !_hasUnsavedChanges &&
        !IsVerifying &&
        GetEditingProfile()?.Verification.IsConnectionAvailable == true;

    public bool IsConnectionPartiallyAvailable =>
        IsEditing &&
        !_hasUnsavedChanges &&
        !IsVerifying &&
        GetEditingProfile()?.Verification.Outcome ==
            ProviderVerificationAggregateOutcome.PartiallySucceeded;

    public bool IsConnectionUnavailable =>
        !IsConnectionAvailable && !IsConnectionPartiallyAvailable;

    public string VerificationTitle
    {
        get
        {
            if (IsVerifying)
            {
                return $"正在串行验证 {Math.Max(1, _verificationTotalModelCount)} 个模型";
            }

            if (IsCreating)
            {
                return "先保存当前配置";
            }

            if (_hasUnsavedChanges)
            {
                return "有未保存更改 · 保存后需重新测试";
            }

            ProviderVerificationSummaryDto? verification =
                GetEditingProfile()?.Verification;

            return verification is null
                ? "连接状态不可用"
                : ProviderVerificationPresentation.GetTitle(verification);
        }
    }

    public string VerificationMessage
    {
        get
        {
            if (IsVerifying)
            {
                return "每个模型最多发送一次极小真实请求且不重试；临时结果只在完整批次持久化后生效。";
            }

            if (IsCreating)
            {
                return "连接测试只使用持久化配置，不会读取尚未保存的输入或密钥。";
            }

            if (_hasUnsavedChanges)
            {
                return "当前字段已有未保存更改；历史结果只对应上一次保存的配置。先保存当前配置再测试。";
            }

            ProviderVerificationSummaryDto? verification =
                GetEditingProfile()?.Verification;

            return verification is null
                ? "无法读取已保存的连接状态。请重新加载设置。"
                : ProviderVerificationPresentation.GetMessage(verification);
        }
    }

    public string VerificationAvailabilityText
    {
        get
        {
            if (IsVerifying)
            {
                return "验证进行中；可取消并恢复最近一次持久化的完整结果。";
            }

            if (IsCreating || _hasUnsavedChanges)
            {
                return "先保存当前配置再测试";
            }

            return IsEditing
                ? "测试只读取已保存配置，不会读取未保存的输入或密钥。"
                : "选择一个已保存的供应商后测试。";
        }
    }

    public string VerificationPrivacyText =>
        "结果已脱敏，仅显示结果类别和必要摘要；不会显示端点、密钥、Header 或响应正文。";

    public string VerificationCostText
    {
        get
        {
            int modelCount = SavedModelCount;
            return modelCount > 1
                ? $"将串行发送最多 {modelCount} 次极小真实请求；每个模型最多一次、不重试，可能产生少量 token/费用。"
                : "会发送一次极小真实请求，不重试，可能产生少量 token/费用。";
        }
    }

    public int SavedModelCount =>
        GetEditingProfile()?.Models.Count ?? 0;

    public bool VerificationRequiresConfirmation => SavedModelCount > 1;

    public string VerificationConfirmationTitle =>
        $"验证全部 {SavedModelCount} 个模型？";

    public string VerificationConfirmationMessage =>
        $"将按保存顺序串行验证 {SavedModelCount} 个模型，最多发送 {SavedModelCount} 次极小真实请求。每个模型最多一次、不重试，可能产生少量 token/费用。";

    public string VerificationModelText
    {
        get
        {
            ProviderProfileDto? profile = GetEditingProfile();
            return profile is null
                ? "已保存模型：保存后显示"
                : $"已保存模型：{profile.Models.Count} 个 · 默认模型：{profile.DefaultModelId}";
        }
    }

    public string VerificationCoverageText
    {
        get
        {
            if (IsVerifying)
            {
                return $"已完成：{_verificationCompletedModelCount}/" +
                    $"{Math.Max(1, _verificationTotalModelCount)}";
            }

            ProviderVerificationSummaryDto? verification =
                GetEditingProfile()?.Verification;
            return verification is null ||
                   verification.Outcome ==
                       ProviderVerificationAggregateOutcome.Unverified
                ? "验证覆盖：尚无记录"
                : $"验证覆盖：已尝试 {verification.AttemptedModelCount}/" +
                  $"{verification.TotalModelCount} · 成功 " +
                  $"{verification.SucceededModelCount}/" +
                  $"{verification.TotalModelCount}";
        }
    }

    public string VerificationCheckedAtText
    {
        get
        {
            DateTimeOffset? checkedAtUtc =
                GetEditingProfile()?.Verification.LastCheckedAtUtc;

            return checkedAtUtc is DateTimeOffset checkedAt
                ? $"上次验证：{checkedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}（本地时间）"
                : "上次验证：尚无记录";
        }
    }

    public string VerificationButtonText
    {
        get
        {
            if (IsVerifying)
            {
                return $"正在验证 {_verificationCompletedModelCount}/" +
                    $"{Math.Max(1, _verificationTotalModelCount)}";
            }

            ProviderVerificationSummaryDto? verification =
                GetEditingProfile()?.Verification;
            bool hasResult = verification is not null &&
                ProviderVerificationPresentation.HasResult(verification);
            int modelCount = SavedModelCount;

            if (modelCount > 1)
            {
                return hasResult
                    ? $"重新测试全部 {modelCount} 个模型"
                    : $"测试全部 {modelCount} 个模型";
            }

            return hasResult ? "重新测试" : "测试连接";
        }
    }

    public string VerificationAutomationName =>
        IsVerifying
            ? "正在验证已保存的供应商连接"
            : CanVerifyConnection
                ? $"{VerificationButtonText}，{ConnectionStatusText}"
                : $"测试连接不可用，{VerificationAvailabilityText}";

    public string VerificationCardAutomationName =>
        $"{ConnectionStatusText}。{VerificationTitle}。{VerificationMessage}";

    public double VerificationProgressMaximum =>
        Math.Max(1, _verificationTotalModelCount);

    public double VerificationProgressValue =>
        Math.Clamp(
            _verificationCompletedModelCount,
            0,
            Math.Max(1, _verificationTotalModelCount));

    public string VerificationProgressText
    {
        get
        {
            int total = Math.Max(1, _verificationTotalModelCount);

            if (_verificationCancellation?.IsCancellationRequested == true)
            {
                return $"正在取消 · {_verificationCompletedModelCount}/{total}";
            }

            return _verificationProgressStage switch
            {
                ProviderVerificationProgressStage.ModelStarted =>
                    $"{_verificationCompletedModelCount}/{total} · 正在验证模型",
                ProviderVerificationProgressStage.ModelCompleted =>
                    $"{_verificationCompletedModelCount}/{total} · 模型验证完成",
                ProviderVerificationProgressStage.Persisting =>
                    $"{_verificationCompletedModelCount}/{total} · 正在保存完整结果",
                _ => $"0/{total} · 正在准备串行验证"
            };
        }
    }

    public string VerificationProgressCurrentModelText =>
        _verificationProgressStage switch
        {
            ProviderVerificationProgressStage.ModelStarted
                when !string.IsNullOrWhiteSpace(_verificationCurrentModelId) =>
                $"当前模型：{_verificationCurrentModelId}",
            ProviderVerificationProgressStage.ModelCompleted
                when !string.IsNullOrWhiteSpace(_verificationCurrentModelId) =>
                $"刚完成：{_verificationCurrentModelId}",
            ProviderVerificationProgressStage.Persisting =>
                "全部临时结果已收集，正在持久化完整批次。",
            _ => "正在读取已保存模型列表。"
        };

    public string VerificationProgressAutomationName =>
        $"{VerificationProgressText}。{VerificationProgressCurrentModelText}";

    public string VerificationCancelAutomationName =>
        _verificationCancellation?.IsCancellationRequested == true
            ? "正在取消模型验证"
            : "取消当前模型验证批次";

    public string ApiKeyStateText
    {
        get
        {
            return SecretChange switch
            {
                SecretChangeMode.Replace when HasStoredApiKey =>
                    "已输入新密钥；保存后替换现有密钥。",
                SecretChangeMode.Replace =>
                    "已输入密钥；保存后写入。",
                SecretChangeMode.Remove =>
                    "已标记移除；保存后删除密钥。",
                _ when HasStoredApiKey =>
                    "密钥已保存；留空会保留，内容不会回填。",
                _ => "当前没有已保存密钥。"
            };
        }
    }

    public bool ShowEndpointChoice => EndpointOptions.Count > 0;

    public bool ShowApiKeySection =>
        SelectedAuthScheme?.Value != ProviderAuthScheme.None ||
        SelectedPreset?.Preset.RequiresApiKey == true;

    public bool ShowApiKeyHeader =>
        SelectedAuthScheme?.Value == ProviderAuthScheme.ApiKeyHeader;

    public bool IsBaseUrlReadOnly =>
        SelectedPreset?.Preset.BaseUrlMode == ProviderBaseUrlMode.Fixed;

    public bool IsApiKeyRequired =>
        SelectedPreset?.Preset.RequiresApiKey == true ||
        SelectedAuthScheme?.Value is
            ProviderAuthScheme.Bearer or
            ProviderAuthScheme.ApiKeyHeader;

    public async Task<bool> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (IsBusy)
        {
            return false;
        }

        IsLoading = true;
        ClearFeedback();
        ClearAllErrors();
        ClearEditor();

        try
        {
            IReadOnlyList<ProviderPresetDto> presets =
                _settingsService.GetPresets()
                ?? throw new InvalidOperationException(
                    "Provider service returned a null preset collection.");

            LoadPresets(presets);

            if (!HasPresets)
            {
                SetFeedback(
                    SettingsFeedbackKind.Error,
                    "没有可用预设",
                    "暂时无法添加供应商，请稍后重试。");
                return false;
            }

            ProviderResult<ProviderSettingsSnapshotDto> result =
                await _settingsService.GetSnapshotAsync(cancellationToken);

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                ApplyLoadError(result.Error!.Code);
                return false;
            }

            ReplaceProfiles(result.Value!.Profiles, null, false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            _profiles.Clear();
            RebuildProviderItems(null);
            SetFeedback(
                SettingsFeedbackKind.Error,
                "无法加载供应商",
                "暂时无法读取供应商设置，请稍后重试。");
            return false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public bool BeginCreate()
    {
        if (!CanStartAdd)
        {
            return false;
        }

        ClearFeedback();
        ClearAllErrors();
        PopulateEmptyDraft();
        EditorMode = ProviderEditorMode.Create;
        SelectedProvider = null;
        SelectedPreset = null;
        SelectedEndpoint = null;
        SetEditingId(null);
        SetUnsavedChanges(false);
        NotifyDraftStateChanged();
        return true;
    }

    public bool BeginEdit(Guid providerId)
    {
        if (IsBusy)
        {
            return false;
        }

        ProviderProfileDto? profile = _profiles.FirstOrDefault(
            item => item.Id == providerId);

        if (profile is null)
        {
            SetFeedback(
                SettingsFeedbackKind.Warning,
                "配置已变化",
                "该供应商已不在列表中，请重新加载设置。");
            return false;
        }

        ProviderListItemViewModel? listItem = Providers.FirstOrDefault(
            item => item.Id == providerId);

        ClearFeedback();
        ClearAllErrors();
        EditorMode = ProviderEditorMode.Edit;
        SelectedProvider = listItem;
        PopulateDraft(profile);
        return true;
    }

    public void CancelEdit()
    {
        if (IsBusy)
        {
            return;
        }

        ClearFeedback();
        ClearAllErrors();
        ClearEditor();
    }

    public bool SelectPreset(string presetId)
    {
        if (!CanChangePreset ||
            !_presetsById.TryGetValue(presetId, out ProviderPresetDto? preset))
        {
            return false;
        }

        ApplyPreset(preset);
        PresetError = null;
        return true;
    }

    public void SelectEndpoint(string endpointId)
    {
        if (!CanEditFields)
        {
            return;
        }

        ProviderEndpointOptionViewModel? endpoint =
            EndpointOptions.FirstOrDefault(item => item.Id == endpointId);

        if (endpoint is null)
        {
            return;
        }

        SelectedEndpoint = endpoint;
        BaseUrl = endpoint.BaseUrl;
    }

    public void SelectProtocol(ProviderProtocol protocol)
    {
        if (!CanEditFields)
        {
            return;
        }

        ProviderProtocolOptionViewModel? option =
            ProtocolOptions.FirstOrDefault(item => item.Value == protocol);

        if (option is null || ReferenceEquals(option, SelectedProtocol))
        {
            return;
        }

        SelectedProtocol = option;
        MarkDraftChanged();
    }

    public void SelectAuthScheme(ProviderAuthScheme authScheme)
    {
        if (!CanEditFields)
        {
            return;
        }

        ProviderAuthSchemeOptionViewModel? option =
            AuthSchemeOptions.FirstOrDefault(item => item.Value == authScheme);

        if (option is null || ReferenceEquals(option, SelectedAuthScheme))
        {
            return;
        }

        SelectedAuthScheme = option;
        AuthSchemeError = null;
        AuthHeaderError = null;
        ApiKeyError = null;
        MarkDraftChanged();
    }

    public void SetApiKeyInputState(bool hasValue)
    {
        ApiKeyError = null;

        if (hasValue)
        {
            SecretChange = SecretChangeMode.Replace;
        }
        else if (SecretChange == SecretChangeMode.Replace)
        {
            SecretChange = SecretChangeMode.Keep;
        }
    }

    public void MarkApiKeyForRemoval()
    {
        if (!CanRemoveApiKey)
        {
            return;
        }

        ApiKeyError = null;
        SecretChange = SecretChangeMode.Remove;
    }

    public void DismissFeedback()
    {
        ClearFeedback();
    }

    public ProviderModelDraftViewModel? AddModel()
    {
        if (!CanAddModel)
        {
            return null;
        }

        ProviderModelDraftViewModel model = CreateModelDraft();
        SubscribeModelDraft(model);
        Models.Add(model);

        if (SelectedDefaultModel is null)
        {
            SelectedDefaultModel = model;
        }

        ModelsError = null;
        NotifyModelCollectionChanged();
        MarkDraftChanged();
        return model;
    }

    public bool RemoveModel(ProviderModelDraftViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (!CanEditFields || !Models.Contains(model))
        {
            return false;
        }

        bool wasDefault = ReferenceEquals(SelectedDefaultModel, model);
        UnsubscribeModelDraft(model);
        Models.Remove(model);

        if (wasDefault)
        {
            SelectedDefaultModel = null;
        }

        ModelsError = null;
        NotifyModelCollectionChanged();
        MarkDraftChanged();
        return true;
    }

    public async Task<ProviderOperationOutcome> SaveAsync(
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        if (IsBusy || !IsEditorOpen)
        {
            return ProviderOperationOutcome.Failure();
        }

        if (!TryValidateDraft(apiKey, out ValidatedDraft? draft))
        {
            SetFeedback(
                SettingsFeedbackKind.Error,
                "请检查输入",
                "修正标记的字段后再次保存。");
            return ProviderOperationOutcome.Failure();
        }

        IsSaving = true;
        ClearFeedback();

        try
        {
            SecretChangeMode secretChange =
                string.IsNullOrEmpty(apiKey)
                    ? SecretChange
                    : SecretChangeMode.Replace;

            SaveProviderProfileCommand command = new(
                _editingId,
                SelectedPreset!.Id,
                DisplayName.Trim(),
                SelectedProtocol!.Value,
                BaseUrl.Trim(),
                SelectedAuthScheme!.Value,
                ApiKeyHeaderName.Trim(),
                draft!.Models,
                DefaultModelId.Trim(),
                draft.CustomHeaders,
                draft.TimeoutSeconds,
                draft.RetryCount,
                IsEnabled,
                MakeDefault,
                secretChange,
                secretChange == SecretChangeMode.Replace ? apiKey : null);

            ProviderResult<ProviderProfileDto> result =
                await _settingsService.SaveProfileAsync(
                    command,
                    cancellationToken);

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                ApplyServiceError(result.Error!.Code);
                return ProviderOperationOutcome.Failure(
                    result.Error.Code);
            }

            ProviderProfileDto savedProfile = result.Value!;
            UpsertProfile(savedProfile);
            RebuildProviderItems(savedProfile.Id);
            EditorMode = ProviderEditorMode.Edit;
            PopulateDraft(savedProfile);

            bool refreshed = await TryRefreshSnapshotAsync(
                savedProfile.Id,
                cancellationToken);

            string connectionStatus =
                ProviderVerificationPresentation.GetStatusText(
                    savedProfile.Verification);
            SetFeedback(
                refreshed
                    ? SettingsFeedbackKind.Success
                    : SettingsFeedbackKind.Warning,
                "已保存",
                refreshed
                    ? $"供应商配置已保存。连接状态：{connectionStatus}。"
                    : $"供应商配置已保存，但列表刷新失败。连接状态：{connectionStatus}。");

            return ProviderOperationOutcome.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetFeedback(
                SettingsFeedbackKind.Error,
                "未保存",
                "暂时无法保存供应商设置，请稍后重试。");
            return ProviderOperationOutcome.Failure();
        }
        finally
        {
            IsSaving = false;
        }
    }

    public async Task<ProviderOperationOutcome> VerifyConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        if (!CanVerifyConnection || _editingId is null)
        {
            return ProviderOperationOutcome.Failure();
        }

        Guid providerId = _editingId.Value;
        long verificationVersion = ++_verificationIntentVersion;
        CancellationTokenSource userCancellation = new();
        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                userCancellation.Token);

        _verificationCancellation = userCancellation;
        _activeVerificationVersion = verificationVersion;
        PrepareVerificationProgress(SavedModelCount);
        IsVerifying = true;
        ClearFeedback();

        try
        {
            IProgress<ProviderVerificationProgressDto> progress =
                new Progress<ProviderVerificationProgressDto>(
                    update => ApplyVerificationProgress(
                        verificationVersion,
                        update));
            ProviderResult<ProviderProfileDto> result =
                await _settingsService.VerifyConnectionAsync(
                    providerId,
                    progress,
                    linkedCancellation.Token);

            linkedCancellation.Token.ThrowIfCancellationRequested();
            _activeVerificationVersion = 0;

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                ProviderErrorCode errorCode = result.Error!.Code;

                if (errorCode == ProviderErrorCode.NotFound)
                {
                    RemoveProfile(providerId);
                    ClearEditor();
                    SetFeedback(
                        SettingsFeedbackKind.Warning,
                        "配置已不存在",
                        "该供应商已不在保存列表中，本地列表已刷新。");
                    return ProviderOperationOutcome.Failure(
                        errorCode,
                        true);
                }

                if (errorCode == ProviderErrorCode.ConfigurationChanged)
                {
                    bool refreshed = await TryRefreshSnapshotAsync(
                        providerId,
                        linkedCancellation.Token);
                    SetFeedback(
                        SettingsFeedbackKind.Warning,
                        "配置已变化",
                        refreshed
                            ? "已载入最新保存配置，请确认后重新测试。"
                            : "供应商配置在验证期间已变化，请重新加载设置后再测试。");
                    return ProviderOperationOutcome.Failure(
                        errorCode,
                        refreshed);
                }

                ApplyServiceError(errorCode);
                return ProviderOperationOutcome.Failure(errorCode);
            }

            ProviderProfileDto verifiedProfile = result.Value!;

            if (verifiedProfile.Id != providerId)
            {
                throw new InvalidOperationException(
                    "Provider service returned a mismatched profile.");
            }

            UpsertProfile(verifiedProfile);
            RebuildProviderItems(providerId);
            EditorMode = ProviderEditorMode.Edit;
            PopulateDraft(verifiedProfile);

            ProviderVerificationSummaryDto verification =
                verifiedProfile.Verification;
            SettingsFeedbackKind feedbackKind = verification.Outcome switch
            {
                ProviderVerificationAggregateOutcome.AllSucceeded =>
                    SettingsFeedbackKind.Success,
                ProviderVerificationAggregateOutcome.PartiallySucceeded or
                ProviderVerificationAggregateOutcome.AllFailed or
                ProviderVerificationAggregateOutcome.Incomplete =>
                    SettingsFeedbackKind.Warning,
                _ => SettingsFeedbackKind.Information
            };
            string feedbackTitle = verification.Outcome switch
            {
                ProviderVerificationAggregateOutcome.AllSucceeded =>
                    "模型验证完成",
                ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                    "部分模型可用",
                ProviderVerificationAggregateOutcome.AllFailed =>
                    "模型验证未通过",
                ProviderVerificationAggregateOutcome.Incomplete =>
                    "模型验证不完整",
                _ => "模型尚未验证"
            };

            SetFeedback(
                feedbackKind,
                feedbackTitle,
                ProviderVerificationPresentation.GetMessage(verification));

            return ProviderOperationOutcome.Success();
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested &&
                  userCancellation.IsCancellationRequested)
        {
            _activeVerificationVersion = 0;
            SetFeedback(
                SettingsFeedbackKind.Information,
                "验证已取消",
                "已丢弃本轮临时结果，并恢复最近一次持久化的完整验证状态。");
            return ProviderOperationOutcome.Failure();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetFeedback(
                SettingsFeedbackKind.Error,
                "验证未完成",
                "暂时无法验证已保存配置，请稍后重试。");
            return ProviderOperationOutcome.Failure();
        }
        finally
        {
            if (ReferenceEquals(
                    _verificationCancellation,
                    userCancellation))
            {
                _activeVerificationVersion = 0;
                ResetVerificationProgress();
                _verificationCancellation = null;
                IsVerifying = false;
            }

            userCancellation.Dispose();
        }
    }

    public bool CancelVerification()
    {
        CancellationTokenSource? cancellation = _verificationCancellation;

        if (!CanCancelVerification || cancellation is null)
        {
            return false;
        }

        cancellation.Cancel();
        OnPropertyChanged(nameof(CanCancelVerification));
        NotifyVerificationProgressChanged();
        return true;
    }

    private void PrepareVerificationProgress(int totalModelCount)
    {
        _verificationProgressStage =
            ProviderVerificationProgressStage.Starting;
        _verificationCompletedModelCount = 0;
        _verificationTotalModelCount = Math.Max(1, totalModelCount);
        _verificationCurrentModelId = null;

        foreach (ProviderModelDraftViewModel model in Models)
        {
            model.BeginVerificationBatch();
        }

        NotifyVerificationProgressChanged();
    }

    private void ApplyVerificationProgress(
        long verificationVersion,
        ProviderVerificationProgressDto progress)
    {
        ArgumentNullException.ThrowIfNull(progress);

        if (_activeVerificationVersion != verificationVersion ||
            _editingId != progress.ProviderId ||
            !IsVerifying ||
            _verificationCancellation?.IsCancellationRequested == true)
        {
            return;
        }

        _verificationProgressStage = progress.Stage;
        _verificationTotalModelCount = Math.Max(
            1,
            progress.TotalModelCount);
        _verificationCompletedModelCount = Math.Clamp(
            progress.CompletedModelCount,
            0,
            _verificationTotalModelCount);
        _verificationCurrentModelId = string.IsNullOrWhiteSpace(
            progress.ModelId)
            ? null
            : progress.ModelId;

        foreach (ProviderModelDraftViewModel model in Models)
        {
            model.SetCurrentVerificationModel(false);
        }

        ProviderModelDraftViewModel? currentModel =
            _verificationCurrentModelId is null
                ? null
                : Models.FirstOrDefault(
                    model => string.Equals(
                        model.ModelId.Trim(),
                        _verificationCurrentModelId,
                        StringComparison.Ordinal));

        if (progress.Stage == ProviderVerificationProgressStage.ModelStarted)
        {
            currentModel?.SetCurrentVerificationModel(true);
        }
        else if (progress.Stage ==
                     ProviderVerificationProgressStage.ModelCompleted &&
                 progress.ModelResult is not null)
        {
            currentModel?.SetTemporaryVerification(progress.ModelResult);
        }

        NotifyVerificationProgressChanged();
    }

    private void ResetVerificationProgress()
    {
        foreach (ProviderModelDraftViewModel model in Models)
        {
            model.EndVerificationBatch();
        }

        _verificationProgressStage = null;
        _verificationCompletedModelCount = 0;
        _verificationTotalModelCount = 0;
        _verificationCurrentModelId = null;
        NotifyVerificationProgressChanged();
    }

    private void NotifyVerificationProgressChanged()
    {
        OnPropertyChanged(nameof(VerificationProgressMaximum));
        OnPropertyChanged(nameof(VerificationProgressValue));
        OnPropertyChanged(nameof(VerificationProgressText));
        OnPropertyChanged(nameof(VerificationProgressCurrentModelText));
        OnPropertyChanged(nameof(VerificationProgressAutomationName));
        OnPropertyChanged(nameof(VerificationCancelAutomationName));
        OnPropertyChanged(nameof(CanCancelVerification));
        NotifyVerificationStateChanged();
    }

    public async Task<ProviderOperationOutcome> DeleteSelectedAsync(
        CancellationToken cancellationToken = default)
    {
        if (IsBusy || !IsEditing || _editingId is null)
        {
            return ProviderOperationOutcome.Failure();
        }

        Guid providerId = _editingId.Value;
        IsDeleting = true;
        ClearFeedback();

        try
        {
            ProviderResult<ProviderProfileDto> result =
                await _settingsService.DeleteProfileAsync(
                    providerId,
                    cancellationToken);

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                if (result.Error!.Code == ProviderErrorCode.NotFound)
                {
                    RemoveProfile(providerId);
                    ClearEditor();
                    SetFeedback(
                        SettingsFeedbackKind.Warning,
                        "配置已不存在",
                        "本地列表已刷新。");
                    return ProviderOperationOutcome.Failure(
                        ProviderErrorCode.NotFound,
                        true);
                }

                ApplyServiceError(result.Error.Code);
                return ProviderOperationOutcome.Failure(
                    result.Error.Code);
            }

            RemoveProfile(providerId);
            ClearEditor();

            bool refreshed = await TryRefreshSnapshotAsync(
                null,
                cancellationToken);

            SetFeedback(
                refreshed
                    ? SettingsFeedbackKind.Success
                    : SettingsFeedbackKind.Warning,
                "已删除",
                refreshed
                    ? "供应商配置已删除。"
                    : "供应商配置已删除，但列表刷新失败。");

            return ProviderOperationOutcome.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            SetFeedback(
                SettingsFeedbackKind.Error,
                "未删除",
                "暂时无法删除供应商设置，请稍后重试。");
            return ProviderOperationOutcome.Failure();
        }
        finally
        {
            IsDeleting = false;
        }
    }

    private void LoadPresets(IReadOnlyList<ProviderPresetDto> presets)
    {
        Presets.Clear();
        _presetsById.Clear();

        foreach (ProviderPresetDto preset in presets)
        {
            if (preset is null ||
                string.IsNullOrWhiteSpace(preset.Id) ||
                _presetsById.ContainsKey(preset.Id))
            {
                continue;
            }

            _presetsById.Add(preset.Id, preset);
            Presets.Add(new ProviderPresetOptionViewModel(preset));
        }

        OnPropertyChanged(nameof(HasPresets));
        OnPropertyChanged(nameof(CanStartAdd));
    }

    private void ApplyPreset(ProviderPresetDto preset)
    {
        _isPopulatingDraft = true;

        try
        {
            SelectedPreset = Presets.First(item => item.Id == preset.Id);
            SelectedProtocol = ProtocolOptions.First(
                item => item.Value == preset.Protocol);
            SelectedAuthScheme = AuthSchemeOptions.First(
                item => item.Value == preset.AuthScheme);
            DisplayName = preset.DisplayName;
            ApiKeyHeaderName = preset.ApiKeyHeaderName;
            BaseUrl = preset.SuggestedBaseUrl;
            EndpointOptions.Clear();

            foreach (ProviderEndpointOptionDto endpoint in preset.EndpointOptions)
            {
                EndpointOptions.Add(
                    new ProviderEndpointOptionViewModel(endpoint));
            }

            SelectedEndpoint = EndpointOptions.FirstOrDefault(
                endpoint => string.Equals(
                    endpoint.BaseUrl,
                    BaseUrl,
                    StringComparison.OrdinalIgnoreCase));

            if (SelectedEndpoint is null &&
                EndpointOptions.Count > 0 &&
                string.IsNullOrWhiteSpace(BaseUrl))
            {
                SelectedEndpoint = EndpointOptions[0];
                BaseUrl = SelectedEndpoint.BaseUrl;
            }
        }
        finally
        {
            _isPopulatingDraft = false;
        }

        SetUnsavedChanges(true);
        NotifyDraftStateChanged();
        OnPropertyChanged(nameof(ShowEndpointChoice));
        OnPropertyChanged(nameof(ShowApiKeySection));
        OnPropertyChanged(nameof(ShowApiKeyHeader));
    }

    private void PopulateDraft(ProviderProfileDto profile)
    {
        _isPopulatingDraft = true;

        try
        {
            SetEditingId(profile.Id);
            SelectedProvider = Providers.FirstOrDefault(
                item => item.Id == profile.Id);

            if (!_presetsById.TryGetValue(
                    profile.PresetId,
                    out ProviderPresetDto? preset))
            {
                SelectedPreset = null;
                SelectedEndpoint = null;
                EndpointOptions.Clear();
                SetFeedback(
                    SettingsFeedbackKind.Error,
                    "预设不可用",
                    "无法识别此配置的预设，请重新加载设置。");
                return;
            }

            SelectedPreset = Presets.First(
                item => item.Id == profile.PresetId);
            SelectedProtocol = ProtocolOptions.First(
                item => item.Value == profile.Protocol);
            SelectedAuthScheme = AuthSchemeOptions.First(
                item => item.Value == profile.AuthScheme);
            DisplayName = profile.DisplayName;
            BaseUrl = profile.BaseUrl;
            ApiKeyHeaderName = profile.ApiKeyHeaderName;
            ReplaceModelDrafts(profile.Models);
            DefaultModelId = profile.DefaultModelId;
            SelectedDefaultModel = Models.FirstOrDefault(
                model => string.Equals(
                    model.ModelId.Trim(),
                    profile.DefaultModelId,
                    StringComparison.Ordinal));
            CustomHeadersText = FormatHeaders(profile.CustomHeaders);
            TimeoutSeconds = profile.TimeoutSeconds;
            RetryCount = profile.RetryCount;
            IsEnabled = profile.IsEnabled;
            MakeDefault = profile.IsDefault;
            HasStoredApiKey = profile.HasApiKey;
            SecretChange = SecretChangeMode.Keep;

            EndpointOptions.Clear();

            foreach (ProviderEndpointOptionDto endpoint in preset.EndpointOptions)
            {
                EndpointOptions.Add(
                    new ProviderEndpointOptionViewModel(endpoint));
            }

            SelectedEndpoint = EndpointOptions.FirstOrDefault(
                endpoint => string.Equals(
                    endpoint.BaseUrl,
                    profile.BaseUrl,
                    StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _isPopulatingDraft = false;
            SetUnsavedChanges(false);
            NotifyDraftStateChanged();
            OnPropertyChanged(nameof(ShowEndpointChoice));
            OnPropertyChanged(nameof(ShowApiKeySection));
            OnPropertyChanged(nameof(ShowApiKeyHeader));
        }
    }

    private void PopulateEmptyDraft()
    {
        _isPopulatingDraft = true;

        try
        {
            SetEditingId(null);
            DisplayName = string.Empty;
            BaseUrl = string.Empty;
            ApiKeyHeaderName = string.Empty;
            ReplaceModelDrafts(Array.Empty<ProviderModelDto>());
            SelectedDefaultModel = null;
            DefaultModelId = string.Empty;
            CustomHeadersText = string.Empty;
            TimeoutSeconds = ProviderRules.DefaultTimeoutSeconds;
            RetryCount = ProviderRules.MinRetryCount;
            IsEnabled = true;
            MakeDefault = false;
            HasStoredApiKey = false;
            SecretChange = SecretChangeMode.Keep;
            SelectedProtocol = null;
            SelectedAuthScheme = null;
            EndpointOptions.Clear();
        }
        finally
        {
            _isPopulatingDraft = false;
        }
    }

    private void ClearEditor()
    {
        PopulateEmptyDraft();
        SelectedProvider = null;
        SelectedPreset = null;
        SelectedEndpoint = null;
        EditorMode = ProviderEditorMode.None;
        SetUnsavedChanges(false);
        NotifyDraftStateChanged();
        OnPropertyChanged(nameof(ShowEndpointChoice));
        OnPropertyChanged(nameof(ShowApiKeySection));
        OnPropertyChanged(nameof(ShowApiKeyHeader));
    }

    private bool TryValidateDraft(
        string? apiKey,
        out ValidatedDraft? draft)
    {
        ClearAllErrors();
        bool isValid = true;

        if (SelectedPreset is null)
        {
            PresetError = "请选择一个供应商预设。";
            isValid = false;
        }

        string displayName = DisplayName.Trim();

        if (displayName.Length == 0)
        {
            DisplayNameError = "请输入显示名称。";
            isValid = false;
        }
        else if (displayName.Length > ProviderRules.MaxDisplayNameLength)
        {
            DisplayNameError =
                $"显示名称不能超过 {ProviderRules.MaxDisplayNameLength} 个字符。";
            isValid = false;
        }
        else if (displayName.Contains('\r') || displayName.Contains('\n'))
        {
            DisplayNameError = "显示名称不能包含换行。";
            isValid = false;
        }

        string baseUrl = BaseUrl.Trim();

        if (baseUrl.Length == 0 ||
            baseUrl.Length > ProviderRules.MaxBaseUrlLength ||
            !Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps))
        {
            BaseUrlError = "请输入有效的 HTTP 或 HTTPS Base URL。";
            isValid = false;
        }

        if (SelectedPreset?.Preset.RequiresApiKey == true &&
            SelectedAuthScheme?.Value == ProviderAuthScheme.None)
        {
            AuthSchemeError =
                "此供应商预设需要选择一种 API 密钥认证方式。";
            isValid = false;
        }

        if (SelectedAuthScheme?.Value == ProviderAuthScheme.ApiKeyHeader)
        {
            string headerName = ApiKeyHeaderName.Trim();

            if (headerName.Length == 0 ||
                headerName.Length > ProviderRules.MaxHeaderNameLength ||
                !IsValidHeaderName(headerName))
            {
                AuthHeaderError = "请输入有效的 API Key Header 名称。";
                isValid = false;
            }
        }

        if (!string.IsNullOrEmpty(apiKey) &&
            apiKey.Length > ProviderRules.MaxApiKeyLength)
        {
            ApiKeyError =
                $"API 密钥不能超过 {ProviderRules.MaxApiKeyLength} 个字符。";
            isValid = false;
        }

        bool hasEffectiveApiKey = SecretChange switch
        {
            SecretChangeMode.Keep => HasStoredApiKey,
            SecretChangeMode.Replace => !string.IsNullOrEmpty(apiKey),
            SecretChangeMode.Remove => false,
            _ => false
        };

        if (IsApiKeyRequired && !hasEffectiveApiKey)
        {
            ApiKeyError = "此预设需要 API 密钥。";
            isValid = false;
        }

        List<SaveProviderModelCommand> models = new();
        HashSet<string> modelIds = new(StringComparer.Ordinal);

        if (Models.Count == 0)
        {
            ModelsError = $"请至少添加一个{ModelReferenceLabel}。";
            isValid = false;
        }
        else if (Models.Count > ProviderRules.MaxModelCount)
        {
            ModelsError =
                $"最多可配置 {ProviderRules.MaxModelCount} 个模型。";
            isValid = false;
        }

        foreach (ProviderModelDraftViewModel model in Models)
        {
            if (!model.TryBuildCommand(
                    out SaveProviderModelCommand? modelCommand))
            {
                isValid = false;
                continue;
            }

            if (!modelIds.Add(modelCommand!.ModelId))
            {
                model.SetDuplicateModelIdError();
                ModelsError = "模型列表中存在重复的模型 ID。";
                isValid = false;
                continue;
            }

            models.Add(modelCommand);
        }

        if (!isValid && string.IsNullOrWhiteSpace(ModelsError))
        {
            ModelsError = "请检查模型卡片中标记的字段。";
        }

        string defaultModel = DefaultModelId.Trim();

        if (defaultModel.Length == 0)
        {
            DefaultModelError = "请选择默认模型。";
            isValid = false;
        }
        else if (!Models.Any(
                     model => string.Equals(
                         model.ModelId.Trim(),
                         defaultModel,
                         StringComparison.Ordinal)))
        {
            DefaultModelError = "默认模型必须来自上方模型列表。";
            isValid = false;
        }

        if (!TryParseHeaders(
                CustomHeadersText,
                out IReadOnlyDictionary<string, string>? headers,
                out string? headersError))
        {
            HeadersError = headersError;
            isValid = false;
        }

        if (!TryReadWholeNumber(
                TimeoutSeconds,
                ProviderRules.MinTimeoutSeconds,
                ProviderRules.MaxTimeoutSeconds,
                out int timeout))
        {
            TimeoutError =
                $"超时必须是 {ProviderRules.MinTimeoutSeconds}–" +
                $"{ProviderRules.MaxTimeoutSeconds} 秒之间的整数。";
            isValid = false;
        }

        if (!TryReadWholeNumber(
                RetryCount,
                ProviderRules.MinRetryCount,
                ProviderRules.MaxRetryCount,
                out int retries))
        {
            RetriesError =
                $"重试次数必须是 {ProviderRules.MinRetryCount}–" +
                $"{ProviderRules.MaxRetryCount} 之间的整数。";
            isValid = false;
        }

        if (MakeDefault && !IsEnabled)
        {
            SetFeedback(
                SettingsFeedbackKind.Error,
                "默认供应商必须启用",
                "请先启用此供应商，或取消“设为默认”。");
            isValid = false;
        }

        if (!isValid)
        {
            draft = null;
            return false;
        }

        draft = new ValidatedDraft(
            models,
            headers!,
            timeout,
            retries);
        return true;
    }

    private ProviderModelDraftViewModel CreateModelDraft(
        ProviderModelDto? model = null)
    {
        string editorKey = $"M{_nextModelEditorKey:D3}";
        _nextModelEditorKey++;

        ProviderModelDraftViewModel draft =
            new ProviderModelDraftViewModel(
                editorKey,
                ReasoningCapabilityOptions,
                ReasoningEffortOptions,
                model);
        draft.SetVerificationMasked(_hasUnsavedChanges);
        return draft;
    }

    private void ReplaceModelDrafts(
        IReadOnlyList<ProviderModelDto> models)
    {
        foreach (ProviderModelDraftViewModel model in Models)
        {
            UnsubscribeModelDraft(model);
        }

        Models.Clear();
        SelectedDefaultModel = null;
        _nextModelEditorKey = 1;

        foreach (ProviderModelDto model in models)
        {
            ProviderModelDraftViewModel draft = CreateModelDraft(model);
            SubscribeModelDraft(draft);
            Models.Add(draft);
        }

        NotifyModelCollectionChanged();
    }

    private void SubscribeModelDraft(
        ProviderModelDraftViewModel model)
    {
        model.DraftChanged += ModelDraft_DraftChanged;
        model.PropertyChanged += ModelDraft_PropertyChanged;
    }

    private void UnsubscribeModelDraft(
        ProviderModelDraftViewModel model)
    {
        model.DraftChanged -= ModelDraft_DraftChanged;
        model.PropertyChanged -= ModelDraft_PropertyChanged;
    }

    private void ModelDraft_DraftChanged(
        object? sender,
        EventArgs e)
    {
        ModelsError = null;
        MarkDraftChanged();
    }

    private void ModelDraft_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (sender is not ProviderModelDraftViewModel model ||
            e.PropertyName != nameof(ProviderModelDraftViewModel.ModelId) ||
            !ReferenceEquals(SelectedDefaultModel, model))
        {
            return;
        }

        DefaultModelId = model.ModelId.Trim();
        DefaultModelError = null;
    }

    private void NotifyModelCollectionChanged()
    {
        OnPropertyChanged(nameof(HasModels));
        OnPropertyChanged(nameof(ModelsCountText));
        OnPropertyChanged(nameof(CanAddModel));
        NotifyVerificationStateChanged();
    }

    private static List<string> ParseNonEmptyLines(string value)
    {
        return value
            .Split(
                new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries)
            .Where(item => item.Length > 0)
            .ToList();
    }

    private static bool TryParseHeaders(
        string value,
        out IReadOnlyDictionary<string, string>? headers,
        out string? error)
    {
        Dictionary<string, string> parsed =
            new(StringComparer.OrdinalIgnoreCase);
        List<string> lines = ParseNonEmptyLines(value);

        if (lines.Count > ProviderRules.MaxHeaderCount)
        {
            headers = null;
            error =
                $"最多可填写 {ProviderRules.MaxHeaderCount} 个 Header。";
            return false;
        }

        foreach (string line in lines)
        {
            int separatorIndex = line.IndexOf(':');

            if (separatorIndex <= 0)
            {
                headers = null;
                error = "每行使用“Header-Name: value”格式。";
                return false;
            }

            string name = line[..separatorIndex].Trim();
            string headerValue = line[(separatorIndex + 1)..].Trim();

            if (name.Length == 0 ||
                name.Length > ProviderRules.MaxHeaderNameLength ||
                !IsValidHeaderName(name) ||
                headerValue.Length == 0 ||
                headerValue.Length > ProviderRules.MaxHeaderValueLength)
            {
                headers = null;
                error = "Header 名称或值无效。";
                return false;
            }

            if (!parsed.TryAdd(name, headerValue))
            {
                headers = null;
                error = $"Header“{name}”重复。";
                return false;
            }
        }

        headers = parsed;
        error = null;
        return true;
    }

    private static bool IsValidHeaderName(string value)
    {
        const string allowedSymbols = "!#$%&'*+-.^_`|~";

        return value.All(
            character =>
                char.IsAsciiLetterOrDigit(character) ||
                allowedSymbols.Contains(character));
    }

    private static bool TryReadWholeNumber(
        double value,
        int minimum,
        int maximum,
        out int result)
    {
        if (double.IsNaN(value) ||
            double.IsInfinity(value) ||
            value != Math.Truncate(value) ||
            value < minimum ||
            value > maximum)
        {
            result = default;
            return false;
        }

        result = (int)value;
        return true;
    }

    private static string FormatHeaders(
        IReadOnlyDictionary<string, string> headers)
    {
        return string.Join(
            Environment.NewLine,
            headers.Select(pair => $"{pair.Key}: {pair.Value}"));
    }

    private void ApplyLoadError(ProviderErrorCode errorCode)
    {
        string message = errorCode switch
        {
            ProviderErrorCode.StorageCorrupted =>
                "供应商设置文件无法读取，请先修复或恢复设置。",
            ProviderErrorCode.StorageUnavailable =>
                "供应商设置存储暂时不可用，请稍后重试。",
            _ => "暂时无法读取供应商设置，请稍后重试。"
        };

        SetFeedback(
            SettingsFeedbackKind.Error,
            "无法加载供应商",
            message);
    }

    private void ApplyServiceError(ProviderErrorCode errorCode)
    {
        string message;

        switch (errorCode)
        {
            case ProviderErrorCode.InvalidPreset:
                PresetError = "请选择有效的供应商预设。";
                message = PresetError;
                break;
            case ProviderErrorCode.InvalidDisplayName:
                DisplayNameError = "请输入有效的显示名称。";
                message = DisplayNameError;
                break;
            case ProviderErrorCode.DisplayNameTooLong:
                DisplayNameError =
                    $"显示名称不能超过 {ProviderRules.MaxDisplayNameLength} 个字符。";
                message = DisplayNameError;
                break;
            case ProviderErrorCode.DuplicateDisplayName:
                DisplayNameError = "已有同名供应商，请使用其他名称。";
                message = DisplayNameError;
                break;
            case ProviderErrorCode.InvalidBaseUrl:
                BaseUrlError = "请输入有效的 Base URL。";
                message = BaseUrlError;
                break;
            case ProviderErrorCode.InvalidAuthScheme:
                AuthSchemeError =
                    "请选择与当前供应商预设兼容的认证方式。";
                message = AuthSchemeError;
                break;
            case ProviderErrorCode.InvalidAuthHeaderName:
                AuthHeaderError = "请输入有效的 API Key Header 名称。";
                message = AuthHeaderError;
                break;
            case ProviderErrorCode.ApiKeyRequired:
                ApiKeyError = "此预设需要 API 密钥。";
                message = ApiKeyError;
                break;
            case ProviderErrorCode.ApiKeyTooLong:
                ApiKeyError =
                    $"API 密钥不能超过 {ProviderRules.MaxApiKeyLength} 个字符。";
                message = ApiKeyError;
                break;
            case ProviderErrorCode.InvalidModelId:
                ModelsError = "模型列表包含无效标识。";
                message = ModelsError;
                break;
            case ProviderErrorCode.InvalidModelDisplayName:
                ModelsError = "模型显示名称无效。";
                message = ModelsError;
                break;
            case ProviderErrorCode.InvalidContextWindowTokens:
                ModelsError = "上下文窗口必须为空或大于 0。";
                message = ModelsError;
                break;
            case ProviderErrorCode.InvalidMaxOutputTokens:
                ModelsError = "最大输出必须为空或大于 0。";
                message = ModelsError;
                break;
            case ProviderErrorCode.MaxOutputExceedsContextWindow:
                ModelsError = "最大输出不能大于上下文窗口。";
                message = ModelsError;
                break;
            case ProviderErrorCode.InvalidReasoningCapability:
                ModelsError = "模型推理能力配置无效。";
                message = ModelsError;
                break;
            case ProviderErrorCode.InvalidReasoningEffort:
                ModelsError = "模型思考强度无效。";
                message = ModelsError;
                break;
            case ProviderErrorCode.InvalidReasoningDefaults:
                ModelsError = "模型默认推理设置与能力类型不一致。";
                message = ModelsError;
                break;
            case ProviderErrorCode.TooManyModels:
                ModelsError =
                    $"最多可填写 {ProviderRules.MaxModelCount} 个模型。";
                message = ModelsError;
                break;
            case ProviderErrorCode.DuplicateModelId:
                ModelsError = "模型列表中存在重复项。";
                message = ModelsError;
                break;
            case ProviderErrorCode.DefaultModelRequired:
                DefaultModelError = "请输入默认模型。";
                message = DefaultModelError;
                break;
            case ProviderErrorCode.DefaultModelNotFound:
                DefaultModelError = "默认模型必须来自模型列表。";
                message = DefaultModelError;
                break;
            case ProviderErrorCode.InvalidHeader:
                HeadersError = "自定义 Header 名称或值无效。";
                message = HeadersError;
                break;
            case ProviderErrorCode.DuplicateHeader:
                HeadersError = "自定义 Header 中存在重复项。";
                message = HeadersError;
                break;
            case ProviderErrorCode.TooManyHeaders:
                HeadersError =
                    $"最多可填写 {ProviderRules.MaxHeaderCount} 个 Header。";
                message = HeadersError;
                break;
            case ProviderErrorCode.InvalidTimeout:
                TimeoutError =
                    $"超时必须在 {ProviderRules.MinTimeoutSeconds}–" +
                    $"{ProviderRules.MaxTimeoutSeconds} 秒之间。";
                message = TimeoutError;
                break;
            case ProviderErrorCode.InvalidRetryCount:
                RetriesError =
                    $"重试次数必须在 {ProviderRules.MinRetryCount}–" +
                    $"{ProviderRules.MaxRetryCount} 之间。";
                message = RetriesError;
                break;
            case ProviderErrorCode.DefaultProviderMustBeEnabled:
                message = "默认供应商必须保持启用。";
                break;
            case ProviderErrorCode.NotFound:
                message = "该供应商已不存在，请重新加载设置。";
                break;
            case ProviderErrorCode.ConfigurationChanged:
                message = "供应商配置已变化，请载入最新保存内容后重新测试。";
                break;
            case ProviderErrorCode.StorageCorrupted:
                message = "供应商设置文件无法读取，请先修复或恢复设置。";
                break;
            case ProviderErrorCode.StorageUnavailable:
                message = "供应商设置存储暂时不可用，请稍后重试。";
                break;
            default:
                message = "暂时无法完成操作，请稍后重试。";
                break;
        }

        SetFeedback(
            SettingsFeedbackKind.Error,
            "操作未完成",
            message);
    }

    private ProviderProfileDto? GetEditingProfile()
    {
        return _editingId is Guid id
            ? _profiles.FirstOrDefault(profile => profile.Id == id)
            : null;
    }

    private async Task<bool> TryRefreshSnapshotAsync(
        Guid? selectedId,
        CancellationToken cancellationToken)
    {
        try
        {
            ProviderResult<ProviderSettingsSnapshotDto> result =
                await _settingsService.GetSnapshotAsync(cancellationToken);

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                return false;
            }

            ReplaceProfiles(
                result.Value!.Profiles,
                selectedId,
                selectedId is not null);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private void ReplaceProfiles(
        IReadOnlyList<ProviderProfileDto> profiles,
        Guid? selectedId,
        bool populateSelectedDraft)
    {
        _profiles.Clear();
        _profiles.AddRange(profiles);
        RebuildProviderItems(selectedId);

        if (populateSelectedDraft && selectedId is Guid id)
        {
            ProviderProfileDto? profile = _profiles.FirstOrDefault(
                item => item.Id == id);

            if (profile is not null)
            {
                EditorMode = ProviderEditorMode.Edit;
                PopulateDraft(profile);
            }
        }
    }

    private void UpsertProfile(ProviderProfileDto savedProfile)
    {
        if (savedProfile.IsDefault)
        {
            for (int index = 0; index < _profiles.Count; index++)
            {
                ProviderProfileDto profile = _profiles[index];

                if (profile.Id != savedProfile.Id && profile.IsDefault)
                {
                    _profiles[index] = profile with { IsDefault = false };
                }
            }
        }

        int existingIndex = _profiles.FindIndex(
            profile => profile.Id == savedProfile.Id);

        if (existingIndex >= 0)
        {
            _profiles[existingIndex] = savedProfile;
        }
        else
        {
            _profiles.Insert(0, savedProfile);
        }
    }

    private void RemoveProfile(Guid providerId)
    {
        _profiles.RemoveAll(profile => profile.Id == providerId);
        RebuildProviderItems(null);
    }

    private void RebuildProviderItems(Guid? selectedId)
    {
        Providers.Clear();

        foreach (ProviderProfileDto profile in _profiles)
        {
            string presetDisplayName =
                _presetsById.TryGetValue(
                    profile.PresetId,
                    out ProviderPresetDto? preset)
                    ? preset.DisplayName
                    : "未知预设";

            Providers.Add(
                new ProviderListItemViewModel(
                    profile,
                    presetDisplayName));
        }

        SelectedProvider = selectedId is null
            ? null
            : Providers.FirstOrDefault(item => item.Id == selectedId.Value);

        RefreshProviderListItemDraftState(_editingId);
        OnPropertyChanged(nameof(HasProviders));
        OnPropertyChanged(nameof(HasNoProviders));
        OnPropertyChanged(nameof(OnboardingTitle));
        OnPropertyChanged(nameof(OnboardingDescription));
    }

    private void ClearAllErrors()
    {
        PresetError = null;
        DisplayNameError = null;
        BaseUrlError = null;
        AuthSchemeError = null;
        AuthHeaderError = null;
        ApiKeyError = null;
        ModelsError = null;
        DefaultModelError = null;
        HeadersError = null;
        TimeoutError = null;
        RetriesError = null;

        foreach (ProviderModelDraftViewModel model in Models)
        {
            model.ClearErrors();
        }
    }

    private void SetFeedback(
        SettingsFeedbackKind kind,
        string title,
        string message)
    {
        FeedbackKind = kind;
        FeedbackTitle = title;
        FeedbackMessage = message;
        OnPropertyChanged(nameof(HasFeedback));
    }

    private void ClearFeedback()
    {
        FeedbackKind = SettingsFeedbackKind.None;
        FeedbackTitle = string.Empty;
        FeedbackMessage = string.Empty;
        OnPropertyChanged(nameof(HasFeedback));
    }

    private void MarkDraftChanged()
    {
        if (_isPopulatingDraft || !IsEditorOpen)
        {
            return;
        }

        SetUnsavedChanges(true);
    }

    private void SetEditingId(Guid? value)
    {
        if (_editingId == value)
        {
            RefreshProviderListItemDraftState(value);
            return;
        }

        Guid? previousId = _editingId;
        _editingId = value;
        RefreshProviderListItemDraftState(previousId);
        RefreshProviderListItemDraftState(value);
    }

    private void RefreshProviderListItemDraftState(Guid? providerId)
    {
        if (providerId is not Guid id)
        {
            return;
        }

        ProviderListItemViewModel? item = Providers.FirstOrDefault(
            provider => provider.Id == id);
        item?.SetHasUnsavedDraftChanges(
            _editingId == id &&
            IsEditing &&
            _hasUnsavedChanges);
        item?.SetIsVerificationInProgress(
            _editingId == id &&
            IsEditing &&
            IsVerifying);
    }

    private void SetUnsavedChanges(bool value)
    {
        if (_hasUnsavedChanges == value)
        {
            return;
        }

        _hasUnsavedChanges = value;

        foreach (ProviderModelDraftViewModel model in Models)
        {
            model.SetVerificationMasked(value);
        }

        OnPropertyChanged(nameof(HasUnsavedChanges));
        RefreshProviderListItemDraftState(_editingId);
        NotifyVerificationStateChanged();
    }

    private void NotifyBusyStateChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(IsMutating));
        OnPropertyChanged(nameof(CanStartAdd));
        OnPropertyChanged(nameof(CanEditFields));
        OnPropertyChanged(nameof(CanAddModel));
        OnPropertyChanged(nameof(CanChangePreset));
        OnPropertyChanged(nameof(CanChangeAuthScheme));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanVerifyConnection));
        OnPropertyChanged(nameof(CanCancelVerification));
        OnPropertyChanged(nameof(CanRemoveApiKey));
        NotifyVerificationStateChanged();
    }

    private void NotifyEditorStateChanged()
    {
        OnPropertyChanged(nameof(IsEditorOpen));
        OnPropertyChanged(nameof(HasUnsavedChanges));
        OnPropertyChanged(nameof(IsCreating));
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(CanEditFields));
        OnPropertyChanged(nameof(CanAddModel));
        OnPropertyChanged(nameof(CanChangePreset));
        OnPropertyChanged(nameof(CanChangeAuthScheme));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(CanVerifyConnection));
        OnPropertyChanged(nameof(CanRemoveApiKey));
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(EditorDescription));
        NotifyVerificationStateChanged();
    }

    private void NotifyDraftStateChanged()
    {
        OnPropertyChanged(nameof(ApiKeyStateText));
        OnPropertyChanged(nameof(CanRemoveApiKey));
        OnPropertyChanged(nameof(CanEditFields));
        OnPropertyChanged(nameof(CanAddModel));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanVerifyConnection));
        NotifyVerificationStateChanged();
    }

    private void NotifyVerificationStateChanged()
    {
        OnPropertyChanged(nameof(ConfigurationStatusText));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(IsConnectionAvailable));
        OnPropertyChanged(nameof(IsConnectionPartiallyAvailable));
        OnPropertyChanged(nameof(IsConnectionUnavailable));
        OnPropertyChanged(nameof(VerificationTitle));
        OnPropertyChanged(nameof(VerificationMessage));
        OnPropertyChanged(nameof(VerificationAvailabilityText));
        OnPropertyChanged(nameof(VerificationCostText));
        OnPropertyChanged(nameof(SavedModelCount));
        OnPropertyChanged(nameof(VerificationRequiresConfirmation));
        OnPropertyChanged(nameof(VerificationConfirmationTitle));
        OnPropertyChanged(nameof(VerificationConfirmationMessage));
        OnPropertyChanged(nameof(VerificationModelText));
        OnPropertyChanged(nameof(VerificationCoverageText));
        OnPropertyChanged(nameof(VerificationCheckedAtText));
        OnPropertyChanged(nameof(VerificationButtonText));
        OnPropertyChanged(nameof(VerificationAutomationName));
        OnPropertyChanged(nameof(VerificationCardAutomationName));
        OnPropertyChanged(nameof(VerificationProgressMaximum));
        OnPropertyChanged(nameof(VerificationProgressValue));
        OnPropertyChanged(nameof(VerificationProgressText));
        OnPropertyChanged(nameof(VerificationProgressCurrentModelText));
        OnPropertyChanged(nameof(VerificationProgressAutomationName));
        OnPropertyChanged(nameof(VerificationCancelAutomationName));
    }

    private static void EnsureValidResult<T>(ProviderResult<T> result)
        where T : class
    {
        bool isValidSuccess =
            result.IsSuccess &&
            result.Value is not null &&
            result.Error is null;

        bool isValidFailure =
            !result.IsSuccess &&
            result.Value is null &&
            result.Error is not null;

        if (!isValidSuccess && !isValidFailure)
        {
            throw new InvalidOperationException(
                "Provider service returned an invalid result.");
        }
    }

    private bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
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






