using AIPromptManager.Providers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace AIPromptManager.Presentation;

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

