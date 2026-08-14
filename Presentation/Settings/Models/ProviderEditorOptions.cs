using AIPromptManager.Providers;
using System;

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

