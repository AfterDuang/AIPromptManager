using AIPromptManager.Workspaces;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace AIPromptManager.Presentation;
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
