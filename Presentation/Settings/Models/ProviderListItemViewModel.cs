using AIPromptManager.Providers;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AIPromptManager.Presentation;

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


