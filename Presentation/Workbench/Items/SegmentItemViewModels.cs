using AIPromptManager.Workspaces;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace AIPromptManager.Presentation;
public sealed class SegmentShotSliceItemViewModel
{
    public SegmentShotSliceItemViewModel(
        SegmentShotSliceDto slice,
        ShotDraftItemViewModel shot)
    {
        Slice = slice ?? throw new ArgumentNullException(nameof(slice));
        Shot = shot ?? throw new ArgumentNullException(nameof(shot));
    }

    internal SegmentShotSliceDto Slice { get; }

    public ShotDraftItemViewModel Shot { get; }

    public string DisplayText =>
        $"【{FormatSeconds(Slice.StartSeconds)}–" +
        $"{FormatSeconds(Slice.EndSeconds)}秒】画面：{Shot.Description}";

    public string AutomationName => DisplayText;

    private static string FormatSeconds(decimal value)
    {
        return value.ToString("0.###");
    }
}

public sealed class SegmentReferenceImageOccurrenceViewModel :
    INotifyPropertyChanged
{
    private readonly SegmentReferenceAssetOccurrenceViewModel _owner;
    private bool _isSelected;

    public SegmentReferenceImageOccurrenceViewModel(
        SegmentReferenceAssetOccurrenceViewModel owner,
        ReferenceImageAttachmentItemViewModel image)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Image = image ?? throw new ArgumentNullException(nameof(image));
    }

    public ReferenceImageAttachmentItemViewModel Image { get; }

    public string AutomationId =>
        $"{_owner.AutomationId}.Image.{Image.Id:N}.Thumbnail";

    public string AutomationName =>
        $"{Image.FileName}，{(IsSelected ? "当前图片" : "选择为当前图片")}，可拖出副本";

    public string DragHelpText =>
        "单击选择为当前图片；拖动到资源管理器或桌面可复制原文件。" +
        "键盘用户可打开大图并使用下载按钮。";

    public bool IsSelected
    {
        get => _isSelected;
        private set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedOutlineVisibility));
            OnPropertyChanged(nameof(AutomationName));
        }
    }

    public Visibility SelectedOutlineVisibility =>
        IsSelected ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Select()
    {
        _owner.SelectReferenceImage(Image.Id);
    }

    internal void SetSelected(bool value)
    {
        IsSelected = value;
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class SegmentReferenceAssetOccurrenceViewModel :
    INotifyPropertyChanged,
    IDisposable
{
    private bool _isExpanded;
    private bool _isDisposed;
    private ReferenceImageAttachmentItemViewModel? _currentReferenceImage;
    private Guid? _selectedReferenceImageId;

    public SegmentReferenceAssetOccurrenceViewModel(
        Guid segmentId,
        ReferenceAssetPromptItemViewModel asset)
    {
        SegmentId = segmentId;
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        Asset.ReferenceImages.CollectionChanged +=
            ReferenceImages_CollectionChanged;
        SynchronizeReferenceImages();
    }

    public Guid SegmentId { get; }

    public ReferenceAssetPromptItemViewModel Asset { get; }

    public ObservableCollection<SegmentReferenceImageOccurrenceViewModel>
        ReferenceImages
    {
        get;
    } = new();

    public ReferenceImageAttachmentItemViewModel? CurrentReferenceImage =>
        _currentReferenceImage;

    public BitmapImage? CurrentPreviewImage =>
        CurrentReferenceImage?.DetailPreviewImage;

    public Visibility CurrentReferenceImageVisibility =>
        CurrentReferenceImage is null
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility MissingReferenceImageVisibility =>
        CurrentReferenceImage is null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ThumbnailSummaryText =>
        $"全部图片 · {ReferenceImages.Count} 张";

    public string AutomationId =>
        $"Workbench.Segments.Card.{SegmentId:N}.ReferenceAsset.{Asset.Id:N}";

    public string PanelAutomationId => $"{AutomationId}.Panel";

    public string ImageAutomationId => $"{AutomationId}.Image";

    public string OpenPreviewAutomationId => $"{AutomationId}.Preview.Open";

    public string MissingImageAutomationId => $"{AutomationId}.Missing";

    public string ReferenceSourceText =>
        $"参考设定 {Asset.Sequence:00}";

    public string AutomationName =>
        $"{Asset.Name}，{ReferenceSourceText}，{Asset.ImagesStatusText}，" +
        (IsExpanded ? "已展开" : "已收起");

    public string PanelAutomationName =>
        $"{Asset.Name}参考素材详情";

    public string OpenPreviewAutomationName => CurrentReferenceImage is null
        ? $"{Asset.Name}尚无可打开的参考图片"
        : $"打开{Asset.Name}的{CurrentReferenceImage.FileName}大图";

    public string ImageAutomationName => CurrentReferenceImage is null
        ? $"{Asset.Name}尚无当前参考图片"
        : $"{Asset.Name}当前参考图片，{CurrentReferenceImage.FileName}";

    public string MissingImageText =>
        $"请在{ReferenceSourceText}中添加图片；添加后这里会自动同步。";

    public string SyncNoteText =>
        $"来自{ReferenceSourceText}；原卡替换、修改或移除图片后这里会同步更新。";

    public bool IsExpanded
    {
        get => _isExpanded;
        private set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ChevronGlyph));
            OnPropertyChanged(nameof(AutomationName));
        }
    }

    public string ChevronGlyph => IsExpanded ? "\uE70E" : "\uE70D";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetExpanded(bool value)
    {
        IsExpanded = value;
    }

    internal void SelectReferenceImage(Guid referenceImageId)
    {
        if (_isDisposed ||
            _selectedReferenceImageId == referenceImageId ||
            !ReferenceImages.Any(item => item.Image.Id == referenceImageId))
        {
            return;
        }

        _selectedReferenceImageId = referenceImageId;
        UpdateSelectedReferenceImage();
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Asset.ReferenceImages.CollectionChanged -=
            ReferenceImages_CollectionChanged;
        if (_currentReferenceImage is not null)
        {
            _currentReferenceImage.PropertyChanged -=
                CurrentReferenceImage_PropertyChanged;
            _currentReferenceImage = null;
        }

        GC.SuppressFinalize(this);
    }

    private void ReferenceImages_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        SynchronizeReferenceImages();
    }

    private void SynchronizeReferenceImages()
    {
        if (_isDisposed)
        {
            return;
        }

        ReferenceImageAttachmentItemViewModel[] desiredImages =
            Asset.ReferenceImages.ToArray();
        HashSet<Guid> desiredImageIds = desiredImages
            .Select(image => image.Id)
            .ToHashSet();

        for (int index = ReferenceImages.Count - 1; index >= 0; index--)
        {
            if (!desiredImageIds.Contains(ReferenceImages[index].Image.Id))
            {
                ReferenceImages.RemoveAt(index);
            }
        }

        for (int desiredIndex = 0;
             desiredIndex < desiredImages.Length;
             desiredIndex++)
        {
            ReferenceImageAttachmentItemViewModel desiredImage =
                desiredImages[desiredIndex];
            int existingIndex = FindReferenceImageIndex(
                desiredImage.Id,
                desiredIndex);

            if (existingIndex < 0)
            {
                ReferenceImages.Insert(
                    desiredIndex,
                    new SegmentReferenceImageOccurrenceViewModel(
                        this,
                        desiredImage));
                continue;
            }

            SegmentReferenceImageOccurrenceViewModel occurrence =
                ReferenceImages[existingIndex];
            if (!ReferenceEquals(occurrence.Image, desiredImage))
            {
                occurrence = new SegmentReferenceImageOccurrenceViewModel(
                    this,
                    desiredImage);
                ReferenceImages[existingIndex] = occurrence;
            }

            if (existingIndex != desiredIndex)
            {
                ReferenceImages.Move(existingIndex, desiredIndex);
            }
        }

        Guid? selectedReferenceImageId = _selectedReferenceImageId;
        if (selectedReferenceImageId is null ||
            !desiredImages.Any(
                image => image.Id == selectedReferenceImageId.Value))
        {
            selectedReferenceImageId =
                desiredImages.FirstOrDefault()?.Id;
        }

        _selectedReferenceImageId = selectedReferenceImageId;
        UpdateSelectedReferenceImage();
        OnPropertyChanged(nameof(ThumbnailSummaryText));
        OnPropertyChanged(nameof(AutomationName));
    }

    private int FindReferenceImageIndex(Guid imageId, int startIndex)
    {
        for (int index = startIndex; index < ReferenceImages.Count; index++)
        {
            if (ReferenceImages[index].Image.Id == imageId)
            {
                return index;
            }
        }

        return -1;
    }

    private void UpdateSelectedReferenceImage()
    {
        foreach (SegmentReferenceImageOccurrenceViewModel occurrence in
                 ReferenceImages)
        {
            occurrence.SetSelected(
                occurrence.Image.Id == _selectedReferenceImageId);
        }

        ReferenceImageAttachmentItemViewModel? currentReferenceImage =
            ReferenceImages.FirstOrDefault(item => item.IsSelected)?.Image;
        if (ReferenceEquals(_currentReferenceImage, currentReferenceImage))
        {
            return;
        }

        if (_currentReferenceImage is not null)
        {
            _currentReferenceImage.PropertyChanged -=
                CurrentReferenceImage_PropertyChanged;
        }

        _currentReferenceImage = currentReferenceImage;
        if (_currentReferenceImage is not null)
        {
            _currentReferenceImage.PropertyChanged +=
                CurrentReferenceImage_PropertyChanged;
        }

        OnPropertyChanged(nameof(CurrentReferenceImage));
        OnPropertyChanged(nameof(CurrentPreviewImage));
        OnPropertyChanged(nameof(CurrentReferenceImageVisibility));
        OnPropertyChanged(nameof(MissingReferenceImageVisibility));
        OnPropertyChanged(nameof(OpenPreviewAutomationName));
        OnPropertyChanged(nameof(ImageAutomationName));
    }

    private void CurrentReferenceImage_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (_isDisposed ||
            !ReferenceEquals(sender, _currentReferenceImage) ||
            (!string.IsNullOrEmpty(e.PropertyName) &&
             e.PropertyName != nameof(
                 ReferenceImageAttachmentItemViewModel.DetailPreviewImage)))
        {
            return;
        }

        OnPropertyChanged(nameof(CurrentPreviewImage));
    }

    private void OnPropertyChanged(
        [CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class SegmentDraftItemViewModel :
    INotifyPropertyChanged,
    IDisposable
{
    private readonly IReadOnlyList<SegmentShotSliceDto> _shotSliceDtos;
    private readonly IReadOnlyList<Guid> _referenceAssetIds;
    private string _generationDescription;
    private string _visualDescription;
    private string _cameraStylePrompt;
    private bool _isReadOnly;
    private bool _isDisposed;

    public SegmentDraftItemViewModel(
        SegmentDraftDto draft,
        IReadOnlyList<ShotDraftItemViewModel> shots,
        IReadOnlyList<ReferenceAssetPromptItemViewModel> referenceAssets)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(shots);
        ArgumentNullException.ThrowIfNull(referenceAssets);

        Id = draft.Id;
        Sequence = draft.Sequence;
        StartSeconds = draft.StartSeconds;
        EndSeconds = draft.EndSeconds;
        _generationDescription = draft.GenerationDescription;
        _cameraStylePrompt = draft.CameraStylePrompt;
        _shotSliceDtos = draft.ShotSlices.ToArray();
        _referenceAssetIds = draft.ReferenceAssetIds.ToArray();

        Dictionary<int, ShotDraftItemViewModel> shotsBySequence = shots
            .ToDictionary(shot => shot.Sequence);
        ShotSlices = _shotSliceDtos
            .Where(slice => shotsBySequence.ContainsKey(slice.ShotSequence))
            .Select(slice => new SegmentShotSliceItemViewModel(
                slice,
                shotsBySequence[slice.ShotSequence]))
            .ToArray();
        _visualDescription = string.IsNullOrWhiteSpace(
            draft.VisualDescription)
            ? ShotSlicesText
            : draft.VisualDescription;
        Dictionary<Guid, ReferenceAssetPromptItemViewModel> assetsById =
            referenceAssets.ToDictionary(asset => asset.Id);
        ReferenceAssets = _referenceAssetIds
            .Where(assetsById.ContainsKey)
            .Select(id => new SegmentReferenceAssetOccurrenceViewModel(
                Id,
                assetsById[id]))
            .ToArray();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid Id { get; }

    public int Sequence { get; }

    public decimal StartSeconds { get; }

    public decimal EndSeconds { get; }

    public decimal DurationSeconds => EndSeconds - StartSeconds;

    public IReadOnlyList<SegmentShotSliceItemViewModel> ShotSlices { get; }

    public IReadOnlyList<SegmentReferenceAssetOccurrenceViewModel>
        ReferenceAssets
    {
        get;
    }

    public string CardTitle => $"段落 {Sequence:00}";

    public string RangeAndDurationText =>
        $"{FormatSeconds(StartSeconds)}–{FormatSeconds(EndSeconds)}s · " +
        $"{FormatSeconds(DurationSeconds)}秒";

    public string ShotSlicesText => string.Join(
        Environment.NewLine,
        ShotSlices.Select(slice => slice.DisplayText));

    public string ShotSlicesAutomationName =>
        $"{CardTitle}画面段落，可编辑并复制";

    public string ReferenceAssetsText => ReferenceAssets.Count == 0
        ? "本段参考素材：无"
        : "本段参考素材";

    public string ReferenceAssetsSummaryText =>
        $"{ReferenceAssets.Count} 项 · " +
        $"{ReferenceAssets.Count(item => item.Asset.HasReferenceImages)} 项已配图";

    public string CardAutomationId =>
        $"Workbench.Segments.Card.{Id:N}";

    public string SelectAutomationId =>
        $"Workbench.Segments.Card.{Id:N}.Select";

    public string DescriptionAutomationId =>
        $"Workbench.Segments.Card.{Id:N}.Description";

    public string StylePromptAutomationId =>
        $"Workbench.Segments.Card.{Id:N}.StylePrompt";

    public string ShotSlicesAutomationId =>
        $"Workbench.Segments.Card.{Id:N}.ShotSlices";

    public string ReferenceAssetsAutomationId =>
        $"Workbench.Segments.Card.{Id:N}.ReferenceAssets";

    public string GenerationDescription
    {
        get => _generationDescription;
        set => SetProperty(
            ref _generationDescription,
            value ?? string.Empty);
    }

    public string VisualDescription
    {
        get => _visualDescription;
        set => SetProperty(ref _visualDescription, value ?? string.Empty);
    }

    public string CameraStylePrompt
    {
        get => _cameraStylePrompt;
        set => SetProperty(ref _cameraStylePrompt, value ?? string.Empty);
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

    internal SegmentDraftDto ToDto()
    {
        return new SegmentDraftDto(
            Id,
            Sequence,
            StartSeconds,
            EndSeconds,
            GenerationDescription,
            _shotSliceDtos,
            CameraStylePrompt,
            _referenceAssetIds)
        {
            VisualDescription = VisualDescription
        };
    }

    internal bool HasSameStructureAs(SegmentDraftDto? source)
    {
        return source is not null &&
            Id == source.Id &&
            Sequence == source.Sequence &&
            StartSeconds == source.StartSeconds &&
            EndSeconds == source.EndSeconds &&
            source.ShotSlices is not null &&
            _shotSliceDtos.SequenceEqual(source.ShotSlices) &&
            source.ReferenceAssetIds is not null &&
            _referenceAssetIds.SequenceEqual(source.ReferenceAssetIds);
    }

    internal bool TryApplyContentFrom(SegmentDraftDto source)
    {
        if (!HasSameStructureAs(source))
        {
            return false;
        }

        GenerationDescription = source.GenerationDescription;
        VisualDescription = source.VisualDescription;
        CameraStylePrompt = source.CameraStylePrompt;
        return true;
    }

    internal void SetReadOnly(bool value)
    {
        IsReadOnly = value;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;

        foreach (SegmentReferenceAssetOccurrenceViewModel occurrence in
                 ReferenceAssets)
        {
            occurrence.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    internal void SetReferenceAssetExpanded(
        Guid referenceAssetId,
        bool isExpanded)
    {
        foreach (SegmentReferenceAssetOccurrenceViewModel occurrence in
                 ReferenceAssets)
        {
            occurrence.SetExpanded(
                isExpanded && occurrence.Asset.Id == referenceAssetId);
        }
    }

    internal void ToggleReferenceAssetExpanded(Guid referenceAssetId)
    {
        SegmentReferenceAssetOccurrenceViewModel? target = ReferenceAssets
            .FirstOrDefault(item => item.Asset.Id == referenceAssetId);

        if (target is null)
        {
            return;
        }

        SetReferenceAssetExpanded(referenceAssetId, !target.IsExpanded);
    }

    internal void CollapseAllReferenceAssets()
    {
        foreach (SegmentReferenceAssetOccurrenceViewModel occurrence in
                 ReferenceAssets)
        {
            occurrence.SetExpanded(false);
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

    private static string FormatSeconds(decimal value)
    {
        return value.ToString("0.###");
    }
}
