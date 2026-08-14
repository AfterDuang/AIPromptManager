using AIPromptManager.Workspaces;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Presentation;
public sealed class ReferenceImageAttachmentItemViewModel :
    INotifyPropertyChanged,
    IDisposable
{
    private const int DetailPreviewMaximumPhysicalPixels = 640;
    private const int ThumbnailMaximumPhysicalPixels = 192;

    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private bool _canRemove;
    private bool _isImageLoadCompleted;
    private bool _isDisposed;
    private uint _originalPixelHeight;
    private uint _originalPixelWidth;
    private BitmapImage? _detailPreviewImage;
    private BitmapImage? _thumbnailImage;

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
        _ = LoadImagesAsync(_lifetimeCancellation.Token);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Guid ReferenceAssetId { get; }

    public Guid Id { get; }

    public string FileName { get; }

    public string LocalPath { get; }

    public long SizeBytes { get; }

    public BitmapImage? ThumbnailImage
    {
        get => _thumbnailImage;
        private set
        {
            if (value is null ||
                _thumbnailImage is not null ||
                _isDisposed)
            {
                return;
            }

            _thumbnailImage = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(ThumbnailImage)));
        }
    }

    public BitmapImage? DetailPreviewImage
    {
        get => _detailPreviewImage;
        private set
        {
            if (value is null ||
                _detailPreviewImage is not null ||
                _isDisposed)
            {
                return;
            }

            _detailPreviewImage = value;
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(nameof(DetailPreviewImage)));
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

    public string DragHelpText =>
        "单击预览；拖动到资源管理器或桌面可复制原文件。" +
        "键盘用户可打开预览并使用下载按钮。";

    public string DimensionsText
    {
        get
        {
            return _originalPixelWidth > 0 && _originalPixelHeight > 0
                    ? $"{_originalPixelWidth} × " +
                        $"{_originalPixelHeight}"
                    : _isImageLoadCompleted
                        ? "无法读取"
                        : "读取中";
        }
    }

    public string PreviewSyncStatusText => DetailPreviewImage is not null
        ? "已同步 · 可用"
        : _isImageLoadCompleted
            ? "已同步 · 预览不可用"
            : "正在读取";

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

    internal async Task<BitmapImage?> LoadFullResolutionImageAsync(
        CancellationToken cancellationToken)
    {
        if (_isDisposed)
        {
            return null;
        }

        CancellationToken lifetimeToken;

        try
        {
            lifetimeToken = _lifetimeCancellation.Token;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }

        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                lifetimeToken);
        CancellationToken token = linkedCancellation.Token;
        token.ThrowIfCancellationRequested();

        StorageFile file = await StorageFile.GetFileFromPathAsync(LocalPath);
        token.ThrowIfCancellationRequested();
        using IRandomAccessStreamWithContentType stream =
            await file.OpenReadAsync();
        token.ThrowIfCancellationRequested();
        BitmapImage image = new();
        await image.SetSourceAsync(stream);
        token.ThrowIfCancellationRequested();
        return _isDisposed ? null : image;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _lifetimeCancellation.Cancel();
        _detailPreviewImage = null;
        _thumbnailImage = null;
        PropertyChanged = null;
        _lifetimeCancellation.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task LoadImagesAsync(CancellationToken cancellationToken)
    {
        BitmapImage? detailPreviewImage = null;
        BitmapImage? thumbnailImage = null;
        uint pixelWidth = 0;
        uint pixelHeight = 0;
        StorageFile? file = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            file = await StorageFile.GetFileFromPathAsync(LocalPath);
            cancellationToken.ThrowIfCancellationRequested();
            using IRandomAccessStreamWithContentType stream =
                await file.OpenReadAsync();
            cancellationToken.ThrowIfCancellationRequested();

            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            pixelWidth = decoder.PixelWidth;
            pixelHeight = decoder.PixelHeight;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            file = null;
        }

        try
        {
            if (file is not null)
            {
                thumbnailImage = await TryLoadDecodedImageAsync(
                    file,
                    pixelWidth,
                    pixelHeight,
                    ThumbnailMaximumPhysicalPixels,
                    cancellationToken);
                detailPreviewImage = await TryLoadDecodedImageAsync(
                    file,
                    pixelWidth,
                    pixelHeight,
                    DetailPreviewMaximumPhysicalPixels,
                    cancellationToken);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (_isDisposed)
        {
            return;
        }

        _originalPixelWidth = pixelWidth;
        _originalPixelHeight = pixelHeight;
        _isImageLoadCompleted = true;
        ThumbnailImage = thumbnailImage;
        DetailPreviewImage = detailPreviewImage;
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(DimensionsText)));
        PropertyChanged?.Invoke(
            this,
            new PropertyChangedEventArgs(nameof(PreviewSyncStatusText)));
    }

    private static async Task<BitmapImage?> TryLoadDecodedImageAsync(
        StorageFile file,
        uint pixelWidth,
        uint pixelHeight,
        int maximumPhysicalPixels,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            BitmapImage image = new()
            {
                DecodePixelType = DecodePixelType.Physical
            };

            if (pixelWidth >= pixelHeight &&
                pixelWidth > maximumPhysicalPixels)
            {
                image.DecodePixelWidth = maximumPhysicalPixels;
            }
            else if (pixelHeight > maximumPhysicalPixels)
            {
                image.DecodePixelHeight = maximumPhysicalPixels;
            }

            using IRandomAccessStreamWithContentType stream =
                await file.OpenReadAsync();
            cancellationToken.ThrowIfCancellationRequested();
            await image.SetSourceAsync(stream);
            cancellationToken.ThrowIfCancellationRequested();
            return image;
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}

public sealed class ReferenceAssetPromptItemViewModel :
    INotifyPropertyChanged,
    IDisposable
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
    private bool _isDisposed;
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

        ReferenceImages.CollectionChanged += ReferenceImages_CollectionChanged;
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

    public bool HasReferenceImages => ReferenceImages.Count > 0;

    public string ImagesStatusText => ReferenceImages.Count == 0
        ? "未添加图片"
        : $"{ReferenceImages.Count} 张图";

    public ReferenceImageAttachmentItemViewModel? CurrentReferenceImage =>
        ReferenceImages.FirstOrDefault();

    public Visibility CurrentReferenceImageVisibility =>
        HasReferenceImages ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MissingReferenceImageVisibility =>
        HasReferenceImages ? Visibility.Collapsed : Visibility.Visible;

    public string KindDisplayName => KindDisplayNames[(int)_kind];

    public string KindShortText => _kind switch
    {
        ReferenceAssetKind.Character => "人",
        ReferenceAssetKind.Outfit => "服",
        ReferenceAssetKind.Prop => "物",
        ReferenceAssetKind.Location => "景",
        ReferenceAssetKind.Vehicle => "车",
        ReferenceAssetKind.Creature => "生",
        ReferenceAssetKind.Graphic => "图",
        ReferenceAssetKind.VisualStyle => "风",
        _ => "其"
    };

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
            OnPropertyChanged(nameof(KindDisplayName));
            OnPropertyChanged(nameof(KindShortText));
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

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        ReferenceImages.CollectionChanged -= ReferenceImages_CollectionChanged;

        foreach (ReferenceImageAttachmentItemViewModel image in ReferenceImages)
        {
            image.Dispose();
        }

        PropertyChanged = null;
        GC.SuppressFinalize(this);
    }

    private void ReferenceImages_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (ReferenceImageAttachmentItemViewModel image in e.OldItems)
            {
                image.Dispose();
            }
        }

        if (!_isDisposed)
        {
            NotifyReferenceImagesChanged();
        }
    }

    private void NotifyReferenceImagesChanged()
    {
        OnPropertyChanged(nameof(ImagesCountText));
        OnPropertyChanged(nameof(HasReferenceImages));
        OnPropertyChanged(nameof(ImagesStatusText));
        OnPropertyChanged(nameof(CurrentReferenceImage));
        OnPropertyChanged(nameof(CurrentReferenceImageVisibility));
        OnPropertyChanged(nameof(MissingReferenceImageVisibility));
        OnPropertyChanged(nameof(CanAddImages));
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
