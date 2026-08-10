using AIPromptManager.Presentation;
using AIPromptManager.Projects;
using AIPromptManager.Providers;
using AIPromptManager.Workspaces;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;

namespace AIPromptManager.Views;

public sealed partial class ProjectWorkbenchView : UserControl, IDisposable
{
    private const double NarrowWidth = 640;
    private const double MediumWidth = 900;
    private const double AgentPanelOverlayWidth = 1000;
    private const double AgentPanelExpandedWidth = 384;
    private const double AgentPanelOverlayExpandedWidth = 360;
    private const float MinimumCanvasZoom = 0.2f;
    private const float MaximumCanvasZoom = 2.0f;
    private const float DefaultCanvasZoom = 1.0f;
    private const float CanvasZoomStep = 1.15f;
    private const double CanvasDotBaseSpacing = 28;
    private const double CanvasDotMinimumViewportSpacing = 22;
    private const double CanvasDotRadius = 1.1;
    private const double CanvasDotMaximumFadeDistance = 160;
    private const double PreviewOverlayViewportRatio = 0.8;
    private const double PreviewOverlayHeaderHeight = 60;
    private const double PreviewOverlayFooterHeight = 74;
    private const double PreviewOverlayImageAreaPadding = 18;
    private const double PreviewOverlayMinimumChromeWidth = 360;
    private const double PreviewOverlayFallbackPixelWidth = 16;
    private const double PreviewOverlayFallbackPixelHeight = 9;

    private readonly Window _ownerWindow;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly Dictionary<int, FrameworkElement> _shotCards = new();
    private readonly Dictionary<Guid, FrameworkElement> _referenceAssetCards =
        new();
    private readonly Dictionary<Guid, FrameworkElement> _segmentCards = new();
    private PointerEventHandler? _workflowPointerWheelHandler;
    private DispatcherQueueTimer? _proposalExpirationTimer;
    private DispatcherQueueTimer? _canvasDotGridRefreshTimer;
    private XamlRoot? _subscribedXamlRoot;
    private bool _isInVisualTree;
    private bool _isDisposed;
    private bool _isUnloaded;
    private bool _isOwnerWindowClosing;
    private bool _managedEventHandlersAttached;
    private bool _timerHandlersAttached;
    private bool _isFilePickerOpen;
    private bool _isRemoveImageDialogOpen;
    private bool _isReferenceImagePreviewOverlayOpen;
    private bool _isReferenceImageExportInProgress;
    private ReferenceImageAttachmentItemViewModel? _previewImage;
    private FrameworkElement? _previewReturnFocusElement;
    private double _previewPixelWidth;
    private double _previewPixelHeight;
    private ContentDialog? _activeReopenDialog;
    private bool _isVisibleLayoutRefreshQueued;
    private bool _isSpacePanKeyDown;
    private bool _isPanning;
    private uint _panningPointerId;
    private Point _panStartPoint;
    private double _panStartHorizontalOffset;
    private double _panStartVerticalOffset;
    private bool _isAgentPanelExpanded = true;
    private bool _agentPanelPreferredExpanded = true;
    private bool? _wasAgentPanelOverlay;
    private bool? _wasNarrowLayout;
    private bool? _wasInitialStage;
    private CancellationTokenSource? _agentPanelTransitionCancellation;
    private long _agentPanelTransitionVersion;
    private bool _hasAppliedInitialHorizontalFit;
    private bool _isInitialHorizontalFitQueued;
    private bool _isCanvasDotGridRefreshPending;
    private bool _isCanvasDotGridTimerRunning;

    public ProjectWorkbenchView(
        Window ownerWindow,
        IProviderSettingsService providerSettingsService,
        IProjectWorkspaceService service,
        IProjectAgentConversationService agentConversationService,
        ProjectSummaryDto project)
    {
        _ownerWindow = ownerWindow
            ?? throw new ArgumentNullException(nameof(ownerWindow));
        ViewModel = new ProjectWorkbenchViewModel(
            providerSettingsService ??
                throw new ArgumentNullException(
                    nameof(providerSettingsService)),
            service ?? throw new ArgumentNullException(nameof(service)),
            agentConversationService ??
                throw new ArgumentNullException(
                    nameof(agentConversationService)),
            project ?? throw new ArgumentNullException(nameof(project)));

        InitializeView();
    }

    public ProjectWorkbenchView(
        Window ownerWindow,
        IProviderSettingsService providerSettingsService,
        IProjectService projectService,
        IProjectWorkspaceService workspaceService,
        IProjectAgentConversationService agentConversationService,
        Func<ProjectSummaryDto, CancellationToken, Task> scratchPromoted)
    {
        _ownerWindow = ownerWindow
            ?? throw new ArgumentNullException(nameof(ownerWindow));
        ViewModel = new ProjectWorkbenchViewModel(
            providerSettingsService ??
                throw new ArgumentNullException(
                    nameof(providerSettingsService)),
            projectService ??
                throw new ArgumentNullException(nameof(projectService)),
            workspaceService ??
                throw new ArgumentNullException(nameof(workspaceService)),
            agentConversationService ??
                throw new ArgumentNullException(
                    nameof(agentConversationService)),
            scratchPromoted ??
                throw new ArgumentNullException(nameof(scratchPromoted)));

        InitializeView();
    }

    private void InitializeView()
    {
        InitializeComponent();
        _proposalExpirationTimer = DispatcherQueue.CreateTimer();
        _proposalExpirationTimer.IsRepeating = false;
        _canvasDotGridRefreshTimer = DispatcherQueue.CreateTimer();
        _canvasDotGridRefreshTimer.Interval = TimeSpan.FromMilliseconds(40);
        _canvasDotGridRefreshTimer.IsRepeating = true;
        AttachTimerHandlers();
        AttachManagedEventHandlers();

        ApplyResponsiveLayout(GetVisibleWorkbenchWidth());
        UpdateVisualState();
        UpdateViewportHud();
        ScheduleAgentProposalExpiration();
    }

    private bool IsXamlTeardownGateActive =>
        _isDisposed || _isUnloaded || _isOwnerWindowClosing;

    private void AttachManagedEventHandlers()
    {
        if (_managedEventHandlersAttached ||
            _isDisposed ||
            _isOwnerWindowClosing)
        {
            return;
        }

        _managedEventHandlersAttached = true;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.ExecutionSelectionChanged +=
            ViewModel_ExecutionSelectionChanged;
        ViewModel.Shots.CollectionChanged += WorkflowCollection_Changed;
        ViewModel.ShotLanes.CollectionChanged += WorkflowCollection_Changed;
        ViewModel.ReferenceAssets.CollectionChanged +=
            WorkflowCollection_Changed;
        ViewModel.Segments.CollectionChanged += WorkflowCollection_Changed;
        ViewModel.AgentConversationTurns.CollectionChanged +=
            AgentConversationTurns_CollectionChanged;

        _workflowPointerWheelHandler =
            WorkflowScrollViewer_PointerWheelChanged;
        WorkflowStack.AddHandler(
            UIElement.PointerWheelChangedEvent,
            _workflowPointerWheelHandler,
            true);
        WorkflowScrollViewer.PointerWheelChanged +=
            WorkflowScrollViewer_PointerWheelChanged;
        WorkflowScrollViewer.PointerPressed +=
            WorkflowScrollViewer_PointerPressed;
        WorkflowScrollViewer.PointerMoved +=
            WorkflowScrollViewer_PointerMoved;
        WorkflowScrollViewer.PointerReleased +=
            WorkflowScrollViewer_PointerReleased;
        WorkflowScrollViewer.PointerCanceled +=
            WorkflowScrollViewer_PointerCanceled;
        WorkflowScrollViewer.PointerCaptureLost +=
            WorkflowScrollViewer_PointerCaptureLost;
        WorkflowScrollViewer.KeyDown += WorkflowScrollViewer_KeyDown;
        WorkflowScrollViewer.KeyUp += WorkflowScrollViewer_KeyUp;
    }

    private void DetachManagedEventHandlers()
    {
        if (!_managedEventHandlersAttached)
        {
            return;
        }

        _managedEventHandlersAttached = false;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.ExecutionSelectionChanged -=
            ViewModel_ExecutionSelectionChanged;
        ViewModel.Shots.CollectionChanged -= WorkflowCollection_Changed;
        ViewModel.ShotLanes.CollectionChanged -= WorkflowCollection_Changed;
        ViewModel.ReferenceAssets.CollectionChanged -=
            WorkflowCollection_Changed;
        ViewModel.Segments.CollectionChanged -= WorkflowCollection_Changed;
        ViewModel.AgentConversationTurns.CollectionChanged -=
            AgentConversationTurns_CollectionChanged;

        if (_workflowPointerWheelHandler is not null)
        {
            WorkflowStack.RemoveHandler(
                UIElement.PointerWheelChangedEvent,
                _workflowPointerWheelHandler);
        }

        WorkflowScrollViewer.PointerWheelChanged -=
            WorkflowScrollViewer_PointerWheelChanged;
        WorkflowScrollViewer.PointerPressed -=
            WorkflowScrollViewer_PointerPressed;
        WorkflowScrollViewer.PointerMoved -=
            WorkflowScrollViewer_PointerMoved;
        WorkflowScrollViewer.PointerReleased -=
            WorkflowScrollViewer_PointerReleased;
        WorkflowScrollViewer.PointerCanceled -=
            WorkflowScrollViewer_PointerCanceled;
        WorkflowScrollViewer.PointerCaptureLost -=
            WorkflowScrollViewer_PointerCaptureLost;
        WorkflowScrollViewer.KeyDown -= WorkflowScrollViewer_KeyDown;
        WorkflowScrollViewer.KeyUp -= WorkflowScrollViewer_KeyUp;
    }

    private void AttachTimerHandlers()
    {
        if (_timerHandlersAttached ||
            _isDisposed ||
            _isOwnerWindowClosing)
        {
            return;
        }

        _timerHandlersAttached = true;
        if (_proposalExpirationTimer is not null)
        {
            _proposalExpirationTimer.Tick += ProposalExpirationTimer_Tick;
        }

        if (_canvasDotGridRefreshTimer is not null)
        {
            _canvasDotGridRefreshTimer.Tick +=
                CanvasDotGridRefreshTimer_Tick;
        }
    }

    private void StopAndDetachTimerHandlers()
    {
        _proposalExpirationTimer?.Stop();
        _canvasDotGridRefreshTimer?.Stop();

        if (!_timerHandlersAttached)
        {
            return;
        }

        _timerHandlersAttached = false;
        if (_proposalExpirationTimer is not null)
        {
            _proposalExpirationTimer.Tick -= ProposalExpirationTimer_Tick;
        }

        if (_canvasDotGridRefreshTimer is not null)
        {
            _canvasDotGridRefreshTimer.Tick -=
                CanvasDotGridRefreshTimer_Tick;
        }
    }

    private void PrepareForVisualTreeUnload()
    {
        HideReferenceImagePreviewOverlayBeforeTeardown();
        DetachSegmentCardTappedHandlers();
        _isUnloaded = true;
        _isInVisualTree = false;
        CancelAgentPanelTransitionForTeardown();
        StopAndDetachTimerHandlers();
        DetachManagedEventHandlers();
        DetachXamlRootChanged();
        _isVisibleLayoutRefreshQueued = false;
        _isInitialHorizontalFitQueued = false;
        _isCanvasDotGridRefreshPending = false;
        _isCanvasDotGridTimerRunning = false;
        _isSpacePanKeyDown = false;
        _isPanning = false;
    }

    internal void PrepareForOwnerWindowClose()
    {
        if (_isDisposed || _isOwnerWindowClosing)
        {
            return;
        }

        HideReferenceImagePreviewOverlayBeforeTeardown();
        ViewModel.CollapseAllSegmentReferenceAssets();
        _isOwnerWindowClosing = true;
        PrepareForVisualTreeUnload();
        _lifetimeCancellation.Cancel();
    }

    public event EventHandler? BackRequested;

    public event EventHandler? ExecutionSelectionChanged;

    public WorkbenchExecutionStatus? CurrentExecutionStatus =>
        ViewModel.CurrentExecutionStatus;

    public void RefreshExecutionVerificationMetadata(
        ProviderSettingsSnapshotDto snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (_isDisposed)
        {
            return;
        }

        ViewModel.RefreshExecutionVerificationMetadata(snapshot);
    }

    public ProjectWorkbenchViewModel ViewModel { get; }

    public async Task LoadAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCancellation.Token);

        bool loaded = await ViewModel.LoadAsync(linkedCancellation.Token);

        if (IsXamlTeardownGateActive)
        {
            return;
        }

        UpdateVisualState();

        if (loaded)
        {
            QueueFocusActiveComposer();
        }
    }

    public async Task<bool> FlushDraftAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCancellation.Token);

        bool saved = await ViewModel.FlushDraftAsync(
            linkedCancellation.Token);

        if (!IsXamlTeardownGateActive)
        {
            UpdateVisualState();
        }

        return saved;
    }

    public async Task<ProjectWorkbenchLifecycleTransitionResult>
        TryPrepareLifecycleTransitionAsync(
            CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        ProjectWorkbenchLifecycleTransitionResult result =
            ViewModel.TryBeginLifecycleTransition();

        if (result != ProjectWorkbenchLifecycleTransitionResult.Acquired)
        {
            if (result == ProjectWorkbenchLifecycleTransitionResult
                    .AgentOperationInProgress)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "当前 Agent 操作正在进行，请完成后重试。");

                if (!IsXamlTeardownGateActive)
                {
                    UpdateVisualState();
                }
            }

            return result;
        }

        try
        {
            bool saved = await FlushDraftAsync(cancellationToken);

            if (!saved)
            {
                ViewModel.EndLifecycleTransition();

                if (!IsXamlTeardownGateActive)
                {
                    UpdateVisualState();
                }

                return ProjectWorkbenchLifecycleTransitionResult.SaveFailed;
            }

            return ProjectWorkbenchLifecycleTransitionResult.Acquired;
        }
        catch
        {
            ViewModel.EndLifecycleTransition();

            if (!IsXamlTeardownGateActive)
            {
                UpdateVisualState();
            }

            throw;
        }
    }

    public void EndLifecycleTransition()
    {
        if (_isDisposed)
        {
            return;
        }

        ViewModel.EndLifecycleTransition();

        if (!IsXamlTeardownGateActive)
        {
            UpdateVisualState();
        }
    }

    public async Task StopAutosaveAndWaitAsync(
        CancellationToken cancellationToken = default)
    {
        if (_isDisposed)
        {
            return;
        }

        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCancellation.Token);

        await ViewModel.StopAutosaveAndWaitAsync(
            linkedCancellation.Token);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        bool isXamlTeardown =
            _isUnloaded || _isOwnerWindowClosing;
        if (!isXamlTeardown)
        {
            HideReferenceImagePreviewOverlayBeforeTeardown();
            DetachSegmentCardTappedHandlers();
        }

        _isDisposed = true;
        _isInVisualTree = false;

        if (isXamlTeardown)
        {
            _activeReopenDialog = null;
            _isRemoveImageDialogOpen = false;
            _isReferenceImagePreviewOverlayOpen = false;
            _isReferenceImageExportInProgress = false;
            _previewImage = null;
            _previewReturnFocusElement = null;
            _previewPixelWidth = 0;
            _previewPixelHeight = 0;
            CancelAgentPanelTransitionForTeardown();
        }
        else
        {
            HideOpenDialogsBeforeDispose();
            DetachXamlRootChanged();
            CancelAgentPanelTransition();
            ClearCanvasDotGrid();
        }

        _lifetimeCancellation.Cancel();
        StopAndDetachTimerHandlers();
        _proposalExpirationTimer = null;
        _canvasDotGridRefreshTimer = null;
        _isCanvasDotGridRefreshPending = false;
        _isCanvasDotGridTimerRunning = false;
        DetachManagedEventHandlers();

        _shotCards.Clear();
        _referenceAssetCards.Clear();
        _segmentCards.Clear();
        ViewModel.Dispose();
        _lifetimeCancellation.Dispose();
        GC.SuppressFinalize(this);
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isDisposed || _isOwnerWindowClosing)
        {
            return;
        }

        _isUnloaded = false;
        _isInVisualTree = true;
        AttachTimerHandlers();
        AttachManagedEventHandlers();
        AttachXamlRootChanged();
        ApplyResponsiveLayout(GetVisibleWorkbenchWidth());
        UpdateVisualState();
        ScheduleAgentProposalExpiration();

        if (ViewModel.IsLoaded && !ViewModel.IsBusy)
        {
            QueueFocusActiveComposer();
        }
    }

    private void RootGrid_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_isDisposed || _isUnloaded)
        {
            return;
        }

        PrepareForVisualTreeUnload();
    }

    private void RootGrid_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        ApplyResponsiveLayout(GetVisibleWorkbenchWidth());
        UpdateReferenceImagePreviewOverlayLayout();
        QueueInitialHorizontalFit();
        QueueCanvasDotGridRefresh();
    }

    private void AttachXamlRootChanged()
    {
        XamlRoot? currentXamlRoot = RootGrid.XamlRoot;

        if (ReferenceEquals(_subscribedXamlRoot, currentXamlRoot))
        {
            return;
        }

        DetachXamlRootChanged();

        if (currentXamlRoot is null)
        {
            return;
        }

        _subscribedXamlRoot = currentXamlRoot;
        _subscribedXamlRoot.Changed += XamlRoot_Changed;
    }

    private void DetachXamlRootChanged()
    {
        if (_subscribedXamlRoot is null)
        {
            return;
        }

        _subscribedXamlRoot.Changed -= XamlRoot_Changed;
        _subscribedXamlRoot = null;
    }

    private void XamlRoot_Changed(
        XamlRoot sender,
        XamlRootChangedEventArgs args)
    {
        if (_isDisposed ||
            !_isInVisualTree ||
            !ReferenceEquals(sender, _subscribedXamlRoot))
        {
            return;
        }

        UpdateReferenceImagePreviewOverlayLayout();
        QueueVisibleLayoutRefresh();
    }

    private void QueueVisibleLayoutRefresh()
    {
        if (_isDisposed ||
            !_isInVisualTree ||
            _isVisibleLayoutRefreshQueued)
        {
            return;
        }

        _isVisibleLayoutRefreshQueued = true;
        bool queued = DispatcherQueue.TryEnqueue(() =>
        {
            _isVisibleLayoutRefreshQueued = false;

            if (_isDisposed || !_isInVisualTree)
            {
                return;
            }

            AttachXamlRootChanged();
            ApplyResponsiveLayout(GetVisibleWorkbenchWidth());
        });

        if (!queued)
        {
            _isVisibleLayoutRefreshQueued = false;
        }
    }

    private double GetVisibleWorkbenchWidth()
    {
        double measuredWidth = RootGrid.ActualWidth;
        double xamlRootVisibleWidth = double.NaN;
        XamlRoot? xamlRoot = RootGrid.XamlRoot;

        if (xamlRoot is not null &&
            IsValidLayoutWidth(xamlRoot.Size.Width))
        {
            double leftOffset = 0;

            try
            {
                Point rootOrigin = RootGrid
                    .TransformToVisual(null)
                    .TransformPoint(new Point(0, 0));

                if (!double.IsNaN(rootOrigin.X) &&
                    !double.IsInfinity(rootOrigin.X))
                {
                    leftOffset = Math.Max(0, rootOrigin.X);
                }
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.Runtime.InteropServices.COMException)
            {
            }

            double remainingWidth = xamlRoot.Size.Width - leftOffset;

            if (IsValidLayoutWidth(remainingWidth))
            {
                xamlRootVisibleWidth = remainingWidth;
            }
        }

        if (IsValidLayoutWidth(measuredWidth) &&
            IsValidLayoutWidth(xamlRootVisibleWidth))
        {
            return Math.Min(measuredWidth, xamlRootVisibleWidth);
        }

        if (IsValidLayoutWidth(xamlRootVisibleWidth))
        {
            return xamlRootVisibleWidth;
        }

        if (IsValidLayoutWidth(measuredWidth))
        {
            return measuredWidth;
        }

        return MediumWidth;
    }

    private async void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        bool transitionAcquired = false;

        try
        {
            ProjectWorkbenchLifecycleTransitionResult result =
                await TryPrepareLifecycleTransitionAsync();

            if (IsXamlTeardownGateActive)
            {
                return;
            }

            if (result != ProjectWorkbenchLifecycleTransitionResult.Acquired)
            {
                return;
            }

            transitionAcquired = true;
            BackRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!_isDisposed)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "暂时无法返回项目中心，请稍后重试。");
                UpdateVisualState();
            }
        }
        finally
        {
            if (transitionAcquired)
            {
                EndLifecycleTransition();
            }
        }
    }

    private async void RetryLoadButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            await LoadAsync();
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
    }

    private async void InitialSendButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            token => ViewModel.GenerateScriptAsync(token),
            ScriptCard);
    }

    private async void ConfirmScriptButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            token => ViewModel.GenerateReferenceAssetsAsync(token),
            ReferenceAssetsStage);
    }

    private async void ConfirmReferenceAssetsButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            token => ViewModel.GenerateShotBreakdownAsync(token),
            ShotsStage);
    }

    private async void ConfirmShotsAndGenerateSegmentsButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            token => ViewModel.GenerateSegmentBreakdownAsync(token),
            SegmentsStage);
    }

    private async void AddReferenceImagesButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isFilePickerOpen || sender is not FrameworkElement element)
        {
            return;
        }

        ReferenceAssetPromptItemViewModel? asset =
            GetReferenceAsset(element.DataContext);

        if (asset is null || !asset.CanAddImages)
        {
            return;
        }

        _isFilePickerOpen = true;

        try
        {
            FileOpenPicker picker = new()
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                ViewMode = PickerViewMode.Thumbnail
            };
            picker.FileTypeFilter.Add(".png");
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");

            nint ownerHwnd = WinRT.Interop.WindowNative.GetWindowHandle(
                _ownerWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                ownerHwnd);

            IReadOnlyList<StorageFile> files =
                await picker.PickMultipleFilesAsync();

            if (IsXamlTeardownGateActive)
            {
                return;
            }

            if (files.Count == 0)
            {
                return;
            }

            IReadOnlyList<string> paths = files
                .Select(file => file.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToArray();

            if (paths.Count == 0)
            {
                return;
            }

            await ImportReferenceImagePathsAsync(asset, paths);
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!_isDisposed)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "暂时无法打开图片选择器，请稍后重试。");
                UpdateVisualState();
            }
        }
        finally
        {
            _isFilePickerOpen = false;
        }
    }

    private async Task ImportReferenceImagePathsAsync(
        ReferenceAssetPromptItemViewModel asset,
        IReadOnlyList<string> paths)
    {
        if (IsXamlTeardownGateActive ||
            !asset.CanAddImages ||
            paths.Count == 0)
        {
            return;
        }

        await ExecuteOperationAsync(
            token => ViewModel.ImportReferenceImagesAsync(
                asset,
                paths,
                token),
            ReferenceAssetsItemsControl);
    }

    private void ReferenceAssetMediaDropSurface_DragOver(
        object sender,
        DragEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            sender is not Border dropSurface ||
            dropSurface.DataContext is not
                ReferenceAssetPromptItemViewModel asset ||
            !asset.CanAddImages ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "导入到此参考设定";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsContentVisible = true;
        dropSurface.BorderBrush = (Brush)Application.Current.Resources[
            "AppSelectionStrokeBrush"];
        dropSurface.BorderThickness = new Thickness(2);
        dropSurface.Background = (Brush)Application.Current.Resources[
            "AppSelectionFillBrush"];
        e.Handled = true;
    }

    private void ReferenceAssetMediaDropSurface_DragLeave(
        object sender,
        DragEventArgs e)
    {
        if (sender is Border dropSurface)
        {
            RestoreReferenceAssetMediaDropSurface(dropSurface);
        }
    }

    private async void ReferenceAssetMediaDropSurface_Drop(
        object sender,
        DragEventArgs e)
    {
        if (sender is not Border dropSurface)
        {
            return;
        }

        RestoreReferenceAssetMediaDropSurface(dropSurface);

        if (IsXamlTeardownGateActive ||
            dropSurface.DataContext is not
                ReferenceAssetPromptItemViewModel asset ||
            !asset.CanAddImages ||
            !e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        try
        {
            IReadOnlyList<IStorageItem> items =
                await e.DataView.GetStorageItemsAsync();

            if (IsXamlTeardownGateActive)
            {
                return;
            }

            string[] paths = items
                .OfType<StorageFile>()
                .Where(file => IsSupportedReferenceImageFile(file.Name))
                .Select(file => file.Path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToArray();

            if (paths.Length == 0)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "请拖入 PNG、JPG 或 JPEG 图片。现有参考图片没有改变。");
                UpdateVisualState();
                return;
            }

            await ImportReferenceImagePathsAsync(asset, paths);
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!IsXamlTeardownGateActive)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "暂时无法读取拖入的图片，请稍后重试。");
                UpdateVisualState();
            }
        }
    }

    private static bool IsSupportedReferenceImageFile(string fileName)
    {
        string extension = System.IO.Path.GetExtension(fileName);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private static void RestoreReferenceAssetMediaDropSurface(
        Border dropSurface)
    {
        dropSurface.BorderBrush = (Brush)Application.Current.Resources[
            "StrokeBrush"];
        dropSurface.BorderThickness = new Thickness(1);
        dropSurface.Background = (Brush)Application.Current.Resources[
            "AppSubtleFillBrush"];
    }

    private async void ReferenceImagePreviewButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            _isReferenceImagePreviewOverlayOpen ||
            _isRemoveImageDialogOpen ||
            _activeReopenDialog is not null ||
            sender is not FrameworkElement element)
        {
            return;
        }

        ReferenceImageAttachmentItemViewModel? selectedImage =
            (element as Button)?.CommandParameter as
                ReferenceImageAttachmentItemViewModel ??
            element.DataContext as ReferenceImageAttachmentItemViewModel;

        if (selectedImage is null)
        {
            return;
        }

        ReferenceAssetPromptItemViewModel? asset =
            ViewModel.ReferenceAssets.FirstOrDefault(
                item => item.Id == selectedImage.ReferenceAssetId);

        if (asset is null)
        {
            return;
        }

        if (!asset.ReferenceImages.Any(image => image.Id == selectedImage.Id))
        {
            return;
        }

        _previewImage = selectedImage;
        _previewReturnFocusElement = element;
        _previewPixelWidth = PreviewOverlayFallbackPixelWidth;
        _previewPixelHeight = PreviewOverlayFallbackPixelHeight;
        _isReferenceImagePreviewOverlayOpen = true;

        try
        {
            ReferenceImagePreviewCaptionText.Text = selectedImage.FileName;
            ReferenceImageExportStatusText.Text = string.Empty;
            ReferenceImagePreviewImage.Source = null;
            ReferenceImagePreviewImage.Visibility = Visibility.Collapsed;
            ReferenceImagePreviewLoadingRing.IsActive = true;
            ReferenceImagePreviewLoadingPanel.Visibility = Visibility.Visible;
            ReferenceImagePreviewFailurePanel.Visibility =
                Visibility.Collapsed;
            DownloadReferenceImageButton.IsEnabled = true;
            ReferenceImagePreviewOverlay.Visibility = Visibility.Visible;
            AutomationProperties.SetName(
                ReferenceImagePreviewOverlay,
                $"参考图片单图预览：{selectedImage.FileName}");
            UpdateReferenceImagePreviewOverlayLayout();
            CloseReferenceImagePreviewButton.Focus(FocusState.Programmatic);

            BitmapImage? previewImage =
                await selectedImage.GetLoadedPreviewImageAsync();

            if (IsXamlTeardownGateActive ||
                !_isReferenceImagePreviewOverlayOpen ||
                !ReferenceEquals(_previewImage, selectedImage))
            {
                return;
            }

            if (previewImage is null ||
                previewImage.PixelWidth <= 0 ||
                previewImage.PixelHeight <= 0)
            {
                ShowReferenceImagePreviewFailure(
                    "无法显示这张图片，但仍可下载原文件。");
                return;
            }

            _previewPixelWidth = previewImage.PixelWidth;
            _previewPixelHeight = previewImage.PixelHeight;
            ReferenceImagePreviewLoadingRing.IsActive = false;
            ReferenceImagePreviewLoadingPanel.Visibility =
                Visibility.Collapsed;
            ReferenceImagePreviewFailurePanel.Visibility =
                Visibility.Collapsed;
            ReferenceImagePreviewImage.Source = previewImage;
            ReferenceImagePreviewImage.Visibility = Visibility.Visible;
            AutomationProperties.SetName(
                ReferenceImagePreviewImage,
                $"正在预览参考图 {selectedImage.FileName}");
            UpdateReferenceImagePreviewOverlayLayout();
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!IsXamlTeardownGateActive &&
                _isReferenceImagePreviewOverlayOpen &&
                ReferenceEquals(_previewImage, selectedImage))
            {
                const string message =
                    "无法显示这张图片，但仍可下载原文件。";
                ViewModel.ReportLifecycleTransitionFailure(message);
                ShowReferenceImagePreviewFailure(message);
                UpdateVisualState();
            }
        }
    }

    private async void DownloadReferenceImageButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            _isReferenceImageExportInProgress ||
            _previewImage is not { } image)
        {
            return;
        }

        _isReferenceImageExportInProgress = true;
        DownloadReferenceImageButton.IsEnabled = false;
        ReferenceImageExportStatusText.Text = string.Empty;

        try
        {
            string extension = Path.GetExtension(image.FileName).ToLowerInvariant();
            if (extension is not ".png" and not ".jpg" and not ".jpeg")
            {
                extension = ".png";
            }

            string suggestedName = Path.GetFileNameWithoutExtension(
                image.FileName);
            if (string.IsNullOrWhiteSpace(suggestedName))
            {
                suggestedName = "参考图片";
            }

            FileSavePicker picker = new()
            {
                DefaultFileExtension = extension,
                SuggestedFileName = suggestedName,
                SuggestedStartLocation = PickerLocationId.PicturesLibrary
            };
            picker.FileTypeChoices.Add(
                extension == ".png" ? "PNG 图片" : "JPEG 图片",
                new List<string> { extension });

            nint ownerHwnd = WinRT.Interop.WindowNative.GetWindowHandle(
                _ownerWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                ownerHwnd);

            StorageFile? destinationFile = await picker.PickSaveFileAsync();

            if (IsXamlTeardownGateActive || destinationFile is null)
            {
                return;
            }

            using Stream destination =
                await destinationFile.OpenStreamForWriteAsync();

            bool exported = await ViewModel.ExportReferenceImageAsync(
                image.ReferenceAssetId,
                image.Id,
                destination,
                _lifetimeCancellation.Token);

            if (IsXamlTeardownGateActive ||
                !_isReferenceImagePreviewOverlayOpen)
            {
                return;
            }

            if (exported)
            {
                await destination.FlushAsync(_lifetimeCancellation.Token);
                if (IsXamlTeardownGateActive ||
                    !_isReferenceImagePreviewOverlayOpen)
                {
                    return;
                }

                ReferenceImageExportStatusText.Text =
                    "已下载到所选位置。";
            }
            else
            {
                ReferenceImageExportStatusText.Text =
                    ViewModel.ErrorMessage ?? "图片下载失败，请稍后重试。";
            }

            AutomationProperties.SetName(
                ReferenceImageExportStatusText,
                ReferenceImageExportStatusText.Text);
            UpdateVisualState();
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!IsXamlTeardownGateActive &&
                _isReferenceImagePreviewOverlayOpen)
            {
                const string message = "无法下载图片，请检查所选位置后重试。";
                ViewModel.ReportLifecycleTransitionFailure(message);
                ReferenceImageExportStatusText.Text = message;
                AutomationProperties.SetName(
                    ReferenceImageExportStatusText,
                    message);
                UpdateVisualState();
            }
        }
        finally
        {
            _isReferenceImageExportInProgress = false;
            if (!IsXamlTeardownGateActive &&
                _isReferenceImagePreviewOverlayOpen)
            {
                DownloadReferenceImageButton.IsEnabled =
                    _previewImage is not null;
            }
        }
    }

    private void CloseReferenceImagePreviewButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        CloseReferenceImagePreviewOverlay(restoreFocus: true);
    }

    private void ReferenceImagePreviewOverlay_KeyDown(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape ||
            !_isReferenceImagePreviewOverlayOpen)
        {
            return;
        }

        CloseReferenceImagePreviewOverlay(restoreFocus: true);
        e.Handled = true;
    }

    private void ReferenceImagePreviewImage_ImageFailed(
        object sender,
        ExceptionRoutedEventArgs e)
    {
        ShowReferenceImagePreviewFailure(
            "无法显示这张图片，但仍可下载原文件。");
    }

    private void ShowReferenceImagePreviewFailure(string message)
    {
        if (IsXamlTeardownGateActive ||
            !_isReferenceImagePreviewOverlayOpen)
        {
            return;
        }

        _previewPixelWidth = PreviewOverlayFallbackPixelWidth;
        _previewPixelHeight = PreviewOverlayFallbackPixelHeight;
        ReferenceImagePreviewLoadingRing.IsActive = false;
        ReferenceImagePreviewLoadingPanel.Visibility = Visibility.Collapsed;
        ReferenceImagePreviewImage.Source = null;
        ReferenceImagePreviewImage.Visibility = Visibility.Collapsed;
        ReferenceImagePreviewFailureText.Text = message;
        ReferenceImagePreviewFailurePanel.Visibility = Visibility.Visible;
        AutomationProperties.SetName(
            ReferenceImagePreviewFailurePanel,
            message);
        UpdateReferenceImagePreviewOverlayLayout();
    }

    private void CloseReferenceImagePreviewOverlay(bool restoreFocus)
    {
        if (IsXamlTeardownGateActive ||
            !_isReferenceImagePreviewOverlayOpen)
        {
            return;
        }

        FrameworkElement? returnFocusElement = _previewReturnFocusElement;
        _isReferenceImagePreviewOverlayOpen = false;
        ReferenceImagePreviewLoadingRing.IsActive = false;
        ReferenceImagePreviewOverlay.Visibility = Visibility.Collapsed;
        ReferenceImagePreviewImage.Source = null;
        _previewImage = null;
        _previewReturnFocusElement = null;
        _previewPixelWidth = 0;
        _previewPixelHeight = 0;

        if (restoreFocus &&
            returnFocusElement is not null &&
            returnFocusElement.XamlRoot is not null)
        {
            returnFocusElement.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateReferenceImagePreviewOverlayLayout()
    {
        if (IsXamlTeardownGateActive ||
            !_isReferenceImagePreviewOverlayOpen)
        {
            return;
        }

        XamlRoot? xamlRoot = RootGrid.XamlRoot;
        if (xamlRoot is null ||
            !IsValidLayoutWidth(xamlRoot.Size.Width) ||
            !IsValidLayoutWidth(xamlRoot.Size.Height))
        {
            return;
        }

        double availableWidth = xamlRoot.Size.Width;
        double availableHeight = xamlRoot.Size.Height;
        if (IsValidLayoutWidth(RootGrid.ActualWidth))
        {
            availableWidth = Math.Min(availableWidth, RootGrid.ActualWidth);
        }

        if (IsValidLayoutWidth(RootGrid.ActualHeight))
        {
            availableHeight = Math.Min(availableHeight, RootGrid.ActualHeight);
        }

        double maximumPanelWidth =
            availableWidth * PreviewOverlayViewportRatio;
        double maximumPanelHeight =
            availableHeight * PreviewOverlayViewportRatio;
        double totalImagePadding = PreviewOverlayImageAreaPadding * 2;
        double totalChromeHeight =
            PreviewOverlayHeaderHeight + PreviewOverlayFooterHeight;
        double maximumImageWidth = Math.Max(
            1,
            maximumPanelWidth - totalImagePadding);
        double maximumImageHeight = Math.Max(
            1,
            maximumPanelHeight - totalChromeHeight - totalImagePadding);
        double pixelWidth = _previewPixelWidth > 0
            ? _previewPixelWidth
            : PreviewOverlayFallbackPixelWidth;
        double pixelHeight = _previewPixelHeight > 0
            ? _previewPixelHeight
            : PreviewOverlayFallbackPixelHeight;
        double imageScale = Math.Min(
            maximumImageWidth / pixelWidth,
            maximumImageHeight / pixelHeight);
        double imageWidth = Math.Max(1, pixelWidth * imageScale);
        double imageHeight = Math.Max(1, pixelHeight * imageScale);
        double minimumPanelWidth = Math.Min(
            PreviewOverlayMinimumChromeWidth,
            maximumPanelWidth);
        double panelWidth = Math.Min(
            maximumPanelWidth,
            Math.Max(minimumPanelWidth, imageWidth + totalImagePadding));
        double panelHeight = Math.Min(
            maximumPanelHeight,
            imageHeight + totalChromeHeight + totalImagePadding);

        if (!IsValidLayoutWidth(panelWidth) ||
            !IsValidLayoutWidth(panelHeight) ||
            !IsValidLayoutWidth(imageWidth) ||
            !IsValidLayoutWidth(imageHeight))
        {
            return;
        }

        ReferenceImagePreviewPanel.Width = panelWidth;
        ReferenceImagePreviewPanel.Height = panelHeight;
        ReferenceImagePreviewImageHost.Width = imageWidth;
        ReferenceImagePreviewImageHost.Height = imageHeight;
    }

    private async void RemoveReferenceImageButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isRemoveImageDialogOpen || sender is not FrameworkElement element)
        {
            return;
        }

        ReferenceAssetPromptItemViewModel? asset;
        ReferenceImageAttachmentItemViewModel? image;

        if (element.DataContext is ShotReferenceImageOccurrenceViewModel occurrence)
        {
            asset = occurrence.Asset;
            image = occurrence.Image;
        }
        else if (element.DataContext is
                 ReferenceImageAttachmentItemViewModel canonicalImage)
        {
            image = canonicalImage;
            asset = ViewModel.ReferenceAssets.FirstOrDefault(
                item => item.Id == canonicalImage.ReferenceAssetId);
        }
        else
        {
            return;
        }

        if (asset is null || image is null || !image.CanRemove)
        {
            return;
        }

        RemoveReferenceImageDialogText.Text =
            $"将从“{asset.Name}”中移除 {image.FileName}，" +
            "并删除工作台保存的本地副本。";

        if (!await ConfirmRemoveReferenceImageAsync())
        {
            return;
        }

        await ExecuteOperationAsync(
            token => ViewModel.RemoveReferenceImageAsync(
                asset,
                image,
                token),
            ReferenceAssetsItemsControl);
    }

    private async void ScriptReopenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ReopenScriptWithConfirmationAsync(
            ScriptCard,
            ScriptTitleTextBox);
    }

    private async void AgentScriptReopenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ReopenScriptWithConfirmationAsync(
            AgentInstructionTextBox,
            AgentInstructionTextBox);
    }

    private async Task ReopenScriptWithConfirmationAsync(
        FrameworkElement successViewportTarget,
        TextBox? successFocusTarget)
    {
        if (!ViewModel.CanReopenScript ||
            !await ConfirmReopenAsync(ReopenScriptDialog))
        {
            return;
        }

        await ExecuteOperationAsync(
            token => ViewModel.ReopenScriptAsync(token),
            successViewportTarget,
            successFocusTarget);
    }

    private async void ReferenceAssetsReopenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ReopenReferenceAssetsWithConfirmationAsync(
            ReferenceAssetsStage,
            null);
    }

    private async void AgentReferenceAssetsReopenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ReopenReferenceAssetsWithConfirmationAsync(
            AgentInstructionTextBox,
            AgentInstructionTextBox);
    }

    private async Task ReopenReferenceAssetsWithConfirmationAsync(
        FrameworkElement successViewportTarget,
        TextBox? successFocusTarget)
    {
        if (!ViewModel.CanReopenReferenceAssets ||
            !await ConfirmReopenAsync(ReopenReferenceAssetsDialog))
        {
            return;
        }

        await ExecuteOperationAsync(
            token => ViewModel.ReopenReferenceAssetsAsync(token),
            successViewportTarget,
            successFocusTarget);
    }

    private async void ShotsReopenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ReopenShotsWithConfirmationAsync(ShotsStage, null);
    }

    private async void AgentShotsReopenButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ReopenShotsWithConfirmationAsync(
            AgentInstructionTextBox,
            AgentInstructionTextBox);
    }

    private async Task ReopenShotsWithConfirmationAsync(
        FrameworkElement successViewportTarget,
        TextBox? successFocusTarget)
    {
        if (!ViewModel.CanReopenShots ||
            !await ConfirmReopenAsync(ReopenShotsDialog))
        {
            return;
        }

        await ExecuteOperationAsync(
            token => ViewModel.ReopenShotsAsync(token),
            successViewportTarget,
            successFocusTarget);
    }

    private void ReopenScriptDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        SetDialogButtonAutomationIds(
            sender,
            "Workbench.Script.Reopen");
    }

    private void ReopenReferenceAssetsDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        SetDialogButtonAutomationIds(
            sender,
            "Workbench.ReferenceAssets.Reopen");
    }

    private void ReopenShotsDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        SetDialogButtonAutomationIds(
            sender,
            "Workbench.Segments.ReopenShots");
    }

    private void RemoveReferenceImageDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        SetDialogButtonAutomationIds(
            sender,
            "Workbench.ReferenceAssets.Image.Remove.Dialog");
    }

    private async Task<bool> ConfirmReopenAsync(ContentDialog dialog)
    {
        if (IsXamlTeardownGateActive ||
            _isRemoveImageDialogOpen ||
            _isReferenceImagePreviewOverlayOpen ||
            _activeReopenDialog is not null)
        {
            return false;
        }

        _activeReopenDialog = dialog;

        try
        {
            if (dialog.XamlRoot is null)
            {
                dialog.XamlRoot = XamlRoot;
            }

            ContentDialogResult result = await dialog.ShowAsync();

            if (IsXamlTeardownGateActive)
            {
                return false;
            }

            return result == ContentDialogResult.Primary;
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
            return false;
        }
        catch
        {
            if (!_isDisposed)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "暂时无法显示重新编辑确认，请稍后重试。");
                UpdateVisualState();
            }

            return false;
        }
        finally
        {
            if (ReferenceEquals(_activeReopenDialog, dialog))
            {
                _activeReopenDialog = null;
            }
        }
    }

    private async Task<bool> ConfirmRemoveReferenceImageAsync()
    {
        if (IsXamlTeardownGateActive ||
            _isRemoveImageDialogOpen ||
            _isReferenceImagePreviewOverlayOpen ||
            _activeReopenDialog is not null)
        {
            return false;
        }

        _isRemoveImageDialogOpen = true;

        try
        {
            if (RemoveReferenceImageDialog.XamlRoot is null)
            {
                RemoveReferenceImageDialog.XamlRoot = XamlRoot;
            }

            ContentDialogResult result =
                await RemoveReferenceImageDialog.ShowAsync();

            if (IsXamlTeardownGateActive)
            {
                return false;
            }

            return result == ContentDialogResult.Primary;
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
            return false;
        }
        catch
        {
            if (!_isDisposed)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "暂时无法显示移除图片确认，请稍后重试。");
                UpdateVisualState();
            }

            return false;
        }
        finally
        {
            _isRemoveImageDialogOpen = false;
        }
    }

    private void HideOpenDialogsBeforeDispose()
    {
        ContentDialog? reopenDialog = _activeReopenDialog;
        _activeReopenDialog = null;
        reopenDialog?.Hide();

        if (_isRemoveImageDialogOpen)
        {
            _isRemoveImageDialogOpen = false;
            RemoveReferenceImageDialog.Hide();
        }

        _isReferenceImageExportInProgress = false;
        _previewImage = null;
        _previewReturnFocusElement = null;
        _previewPixelWidth = 0;
        _previewPixelHeight = 0;
    }

    private void HideReferenceImagePreviewOverlayBeforeTeardown()
    {
        if (!_isReferenceImagePreviewOverlayOpen ||
            IsXamlTeardownGateActive)
        {
            return;
        }

        _isReferenceImagePreviewOverlayOpen = false;
        ReferenceImagePreviewLoadingRing.IsActive = false;
        ReferenceImagePreviewOverlay.Visibility = Visibility.Collapsed;
        ReferenceImagePreviewImage.Source = null;
        _isReferenceImageExportInProgress = false;
        _previewImage = null;
        _previewReturnFocusElement = null;
        _previewPixelWidth = 0;
        _previewPixelHeight = 0;
    }

    private void FeedbackInfoBar_Closed(
        InfoBar sender,
        InfoBarClosedEventArgs args)
    {
        if (!_isDisposed)
        {
            ViewModel.DismissError();
        }
    }

    private async void AgentPanelToggleButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (_isDisposed)
        {
            return;
        }

        double visibleWidth = GetVisibleWorkbenchWidth();
        bool targetExpanded = !_isAgentPanelExpanded;
        _isAgentPanelExpanded = targetExpanded;

        if (!IsAgentPanelOverlay(visibleWidth))
        {
            _agentPanelPreferredExpanded = targetExpanded;
        }

        ApplyInitialComposerLayout(visibleWidth);
        UpdateAgentPanelTogglePresentation();
        await TransitionAgentPanelAsync(targetExpanded, visibleWidth);
    }

    private async Task TransitionAgentPanelAsync(
        bool targetExpanded,
        double width)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        if (!IsValidLayoutWidth(width))
        {
            width = MediumWidth;
        }

        CancellationTokenSource transitionCancellation =
            BeginAgentPanelTransition(out long transitionVersion);
        CancellationToken cancellationToken = transitionCancellation.Token;
        bool isOverlay = IsAgentPanelOverlay(width);

        try
        {
            if (targetExpanded)
            {
                PrepareExpandedAgentPanelLayout(width, isOverlay);
                WorkbenchBodyGrid.UpdateLayout();

                if (!IsCurrentAgentPanelTransition(
                        transitionVersion,
                        transitionCancellation,
                        targetExpanded))
                {
                    return;
                }

                await AppMotion.ShowAsync(
                    AgentPanel,
                    AppMotion.PanelOffset,
                    0,
                    AppMotion.EmphasizedDurationMilliseconds,
                    cancellationToken);

                if (!IsCurrentAgentPanelTransition(
                        transitionVersion,
                        transitionCancellation,
                        targetExpanded))
                {
                    return;
                }

                AppMotion.SetVisualState(AgentPanel, 1);
                AgentPanel.IsHitTestVisible = true;
                return;
            }

            bool focusWasInAgentPanel =
                AgentPanel.Visibility == Visibility.Visible &&
                IsFocusWithinAgentPanel();

            AgentPanel.IsHitTestVisible = false;

            if (focusWasInAgentPanel)
            {
                AgentPanelToggleButton.Focus(FocusState.Programmatic);
            }

            await AppMotion.HideAsync(
                AgentPanel,
                AppMotion.PanelOffset,
                0,
                AppMotion.StandardDurationMilliseconds,
                cancellationToken);

            if (IsCurrentAgentPanelTransition(
                    transitionVersion,
                    transitionCancellation,
                    targetExpanded))
            {
                CommitCollapsedAgentPanelLayout(isOverlay);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (IsCurrentAgentPanelTransition(
                    transitionVersion,
                    transitionCancellation,
                    targetExpanded))
            {
                ApplyAgentPanelLayout(width);
            }
        }
        finally
        {
            if (ReferenceEquals(
                    _agentPanelTransitionCancellation,
                    transitionCancellation))
            {
                _agentPanelTransitionCancellation = null;
            }

            transitionCancellation.Dispose();
        }
    }

    private CancellationTokenSource BeginAgentPanelTransition(
        out long transitionVersion)
    {
        transitionVersion = ++_agentPanelTransitionVersion;

        CancellationTokenSource? previous =
            _agentPanelTransitionCancellation;
        _agentPanelTransitionCancellation = null;
        previous?.Cancel();

        AppMotion.Supersede(AgentPanel);

        CancellationTokenSource current =
            CancellationTokenSource.CreateLinkedTokenSource(
                _lifetimeCancellation.Token);
        _agentPanelTransitionCancellation = current;
        return current;
    }

    private void CancelAgentPanelTransition()
    {
        ++_agentPanelTransitionVersion;

        CancellationTokenSource? current =
            _agentPanelTransitionCancellation;
        _agentPanelTransitionCancellation = null;
        current?.Cancel();

        AppMotion.Supersede(AgentPanel);
    }

    private void CancelAgentPanelTransitionForTeardown()
    {
        ++_agentPanelTransitionVersion;
        _agentPanelTransitionCancellation = null;

        // Completing the abandoned motion wakes its awaited continuation,
        // which owns and disposes the transition CTS. Do not synchronously
        // cancel that CTS during native window teardown.
        AppMotion.AbandonForTeardown(AgentPanel);
    }

    private bool IsCurrentAgentPanelTransition(
        long transitionVersion,
        CancellationTokenSource transitionCancellation,
        bool targetExpanded)
    {
        return !IsXamlTeardownGateActive &&
            transitionVersion == _agentPanelTransitionVersion &&
            ReferenceEquals(
                _agentPanelTransitionCancellation,
                transitionCancellation) &&
            !transitionCancellation.IsCancellationRequested &&
            _isAgentPanelExpanded == targetExpanded;
    }

    private async void SendAgentRequestButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            ViewModel.PrepareAgentRevisionAsync,
            AgentProposalPanel);
    }

    private async void ApplyAgentProposalButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            ViewModel.ApplyAgentProposalAsync,
            AgentPanel);
    }

    private async void DiscardAgentProposalButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        await ExecuteOperationAsync(
            ViewModel.DiscardAgentProposalAsync,
            AgentInstructionTextBox,
            AgentInstructionTextBox);
    }

    private void AgentFeedbackInfoBar_Closed(
        InfoBar sender,
        InfoBarClosedEventArgs args)
    {
        if (!_isDisposed)
        {
            ViewModel.DismissAgentError();
        }
    }

    private void ScriptSelectButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        SelectScriptAgentTarget();
    }

    private void SelectScriptStageButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.SelectScriptStageAgentTarget();
        UpdateVisualState();
    }

    private void SelectReferenceAssetsStageButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.SelectReferenceAssetStageAgentTarget();
        UpdateVisualState();
    }

    private void SelectShotsStageButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.SelectShotStageAgentTarget();
        UpdateVisualState();
    }

    private void SelectSegmentsStageButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        ViewModel.SelectSegmentStageAgentTarget();
        UpdateVisualState();
    }

    private void ShotSelectButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.DataContext is ShotLaneItemViewModel lane)
        {
            SelectShotAgentTarget(lane.Shot.Sequence);
        }
    }

    private void ReferenceAssetSelectButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.DataContext is ReferenceAssetPromptItemViewModel asset)
        {
            SelectReferenceAssetAgentTarget(asset.Id);
        }
    }

    private void SegmentSelectButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (!IsXamlTeardownGateActive &&
            sender is DependencyObject source &&
            TryGetSegmentId(source, out Guid segmentId))
        {
            SelectSegmentAgentTarget(segmentId);
        }
    }

    private void SegmentReferenceAssetToggleButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (!TryGetSegmentReferenceAccordionContext(
                sender,
                out SegmentDraftItemViewModel segment,
                out Guid referenceAssetId))
        {
            return;
        }

        segment.ToggleReferenceAssetExpanded(referenceAssetId);
    }

    private void SegmentReferenceAssetToggleButton_KeyDown(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key is not VirtualKey.Left and not VirtualKey.Right ||
            !TryGetSegmentReferenceAccordionContext(
                sender,
                out SegmentDraftItemViewModel segment,
                out Guid referenceAssetId))
        {
            return;
        }

        segment.SetReferenceAssetExpanded(
            referenceAssetId,
            e.Key == VirtualKey.Right);
        e.Handled = true;
    }

    private void SegmentReferenceImageThumbnailButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            sender is not Button button ||
            button.CommandParameter is not
                SegmentReferenceImageOccurrenceViewModel imageOccurrence)
        {
            return;
        }

        imageOccurrence.Select();
    }

    private bool TryGetSegmentReferenceAccordionContext(
        object sender,
        out SegmentDraftItemViewModel segment,
        out Guid referenceAssetId)
    {
        segment = null!;
        referenceAssetId = Guid.Empty;

        if (IsXamlTeardownGateActive ||
            sender is not Button button ||
            button.CommandParameter is not Guid candidateReferenceAssetId ||
            candidateReferenceAssetId == Guid.Empty ||
            !TryGetSegmentId(button, out Guid segmentId))
        {
            return false;
        }

        SegmentDraftItemViewModel? candidateSegment =
            ViewModel.Segments.FirstOrDefault(
                item => item.Id == segmentId);

        if (candidateSegment is null)
        {
            return false;
        }

        segment = candidateSegment;
        referenceAssetId = candidateReferenceAssetId;
        return true;
    }

    private void ScriptCard_Tapped(
        object sender,
        TappedRoutedEventArgs e)
    {
        SelectScriptAgentTarget();
    }

    private void ShotCard_Tapped(
        object sender,
        TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.DataContext is ShotLaneItemViewModel lane)
        {
            SelectShotAgentTarget(lane.Shot.Sequence);
        }
    }

    private void ReferenceAssetCard_Tapped(
        object sender,
        TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement element &&
            element.DataContext is ReferenceAssetPromptItemViewModel asset)
        {
            SelectReferenceAssetAgentTarget(asset.Id);
        }
    }

    private void SegmentCard_Tapped(
        object sender,
        TappedRoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            sender is not FrameworkElement element)
        {
            return;
        }

        if (IsSourceWithinButton(
                e.OriginalSource as DependencyObject,
                element))
        {
            e.Handled = true;
            return;
        }

        if (!TryGetSegmentId(element, out Guid segmentId))
        {
            return;
        }

        SelectSegmentAgentTarget(segmentId);
        e.Handled = true;
    }

    private static bool IsSourceWithinButton(
        DependencyObject? source,
        DependencyObject boundary)
    {
        DependencyObject? current = source;

        while (current is not null && !ReferenceEquals(current, boundary))
        {
            if (current is Button)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void SegmentCardControl_GotFocus(
        object sender,
        RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        if (sender is DependencyObject source &&
            TryGetSegmentId(source, out Guid segmentId))
        {
            SelectSegmentAgentTarget(segmentId);
        }
    }

    private static bool TryGetSegmentId(
        DependencyObject? source,
        out Guid segmentId)
    {
        DependencyObject? current = source;

        while (current is not null)
        {
            if (current is FrameworkElement element &&
                element.Tag is Guid candidateId &&
                candidateId != Guid.Empty)
            {
                segmentId = candidateId;
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        segmentId = Guid.Empty;
        return false;
    }

    private void WorkflowCard_KeyDown(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key is not VirtualKey.Enter and not VirtualKey.Space ||
            e.OriginalSource is TextBox or ComboBox or Button)
        {
            return;
        }

        if (ReferenceEquals(sender, ScriptCard))
        {
            SelectScriptAgentTarget();
        }
        else if (sender is FrameworkElement element)
        {
            switch (element.DataContext)
            {
                case ShotLaneItemViewModel lane:
                    SelectShotAgentTarget(lane.Shot.Sequence);
                    break;
                case ReferenceAssetPromptItemViewModel asset:
                    SelectReferenceAssetAgentTarget(asset.Id);
                    break;
                case SegmentDraftItemViewModel segment:
                    SelectSegmentAgentTarget(segment.Id);
                    break;
                default:
                    return;
            }
        }

        e.Handled = true;
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape)
        {
            return;
        }

        if (_isReferenceImagePreviewOverlayOpen)
        {
            CloseReferenceImagePreviewOverlay(restoreFocus: true);
            _isSpacePanKeyDown = false;
            e.Handled = true;
            return;
        }

        ClearAgentTarget();
        _isSpacePanKeyDown = false;
        e.Handled = true;
    }

    private void WorkflowScrollViewer_Tapped(
        object sender,
        TappedRoutedEventArgs e)
    {
        if (_isPanning ||
            IsWorkflowCardSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        ClearAgentTarget();
    }

    private void SelectScriptAgentTarget()
    {
        ViewModel.SelectScriptAgentTarget();
        UpdateSelectionVisuals();
        UpdateVisualState();
    }

    private void SelectShotAgentTarget(int shotSequence)
    {
        ViewModel.SelectShotAgentTarget(shotSequence);
        UpdateSelectionVisuals();
        UpdateVisualState();
    }

    private void SelectReferenceAssetAgentTarget(Guid referenceAssetId)
    {
        ViewModel.SelectReferenceAssetAgentTarget(referenceAssetId);
        UpdateSelectionVisuals();
        UpdateVisualState();
    }

    private void SelectSegmentAgentTarget(Guid segmentId)
    {
        ViewModel.SelectSegmentAgentTarget(segmentId);
        UpdateSelectionVisuals();
        UpdateVisualState();
    }

    private void ClearAgentTarget()
    {
        ViewModel.ClearAgentTarget();
        UpdateSelectionVisuals();
        UpdateVisualState();
    }

    private bool IsWorkflowCardSource(DependencyObject? source)
    {
        if (TryGetSegmentId(source, out _))
        {
            return true;
        }

        DependencyObject? current = source;

        while (current is not null)
        {
            if (ReferenceEquals(current, ScriptCard) ||
                ReferenceEquals(current, SelectScriptStageButton) ||
                ReferenceEquals(
                    current,
                    SelectReferenceAssetsStageButton) ||
                ReferenceEquals(current, SelectShotsStageButton) ||
                ReferenceEquals(current, SelectSegmentsStageButton))
            {
                return true;
            }

            if (current is FrameworkElement element &&
                element.DataContext is
                    ShotLaneItemViewModel or
                    ReferenceAssetPromptItemViewModel or
                    SegmentDraftItemViewModel)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void AgentConversationTurns_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        UpdateVisualState();

        if (!_isInVisualTree || _isDisposed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed || !_isInVisualTree)
            {
                return;
            }

            AgentPanelScrollViewer.ChangeView(
                null,
                AgentPanelScrollViewer.ScrollableHeight,
                null,
                true);
        });
    }

    private void WorkflowCollection_Changed(
        object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        UpdateWorkflowListAutomationNames();
    }

    private void ShotCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            sender is not FrameworkElement card)
        {
            return;
        }

        if (card.DataContext is not ShotLaneItemViewModel lane)
        {
            return;
        }

        RemoveCardReferences(_shotCards, card);
        _shotCards[lane.Shot.Sequence] = card;
        UpdateSelectionVisuals();
    }

    private void ReferenceAssetCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            sender is not FrameworkElement card)
        {
            return;
        }

        if (card.DataContext is not ReferenceAssetPromptItemViewModel asset)
        {
            return;
        }

        RemoveCardReferences(_referenceAssetCards, card);
        _referenceAssetCards[asset.Id] = card;
        UpdateSelectionVisuals();
    }

    private void SegmentCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (IsXamlTeardownGateActive ||
            sender is not FrameworkElement card ||
            !TryGetSegmentId(card, out Guid segmentId))
        {
            return;
        }

        card.RemoveHandler(
            UIElement.TappedEvent,
            new TappedEventHandler(SegmentCard_Tapped));
        card.AddHandler(
            UIElement.TappedEvent,
            new TappedEventHandler(SegmentCard_Tapped),
            true);
        RemoveCardReferences(_segmentCards, card);
        _segmentCards[segmentId] = card;
        UpdateSelectionVisuals();
    }

    private void WorkflowNode_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element)
        {
            return;
        }

        element.RemoveHandler(
            UIElement.TappedEvent,
            new TappedEventHandler(SegmentCard_Tapped));

        if (_isDisposed)
        {
            return;
        }

        RemoveCardReferences(_shotCards, element);
        RemoveCardReferences(_referenceAssetCards, element);
        RemoveCardReferences(_segmentCards, element);
    }

    private void DetachSegmentCardTappedHandlers()
    {
        foreach (FrameworkElement card in _segmentCards.Values)
        {
            card.RemoveHandler(
                UIElement.TappedEvent,
                new TappedEventHandler(SegmentCard_Tapped));
        }
    }

    private static void RemoveCardReferences<TKey>(
        Dictionary<TKey, FrameworkElement> cards,
        FrameworkElement card)
        where TKey : notnull
    {
        while (true)
        {
            TKey keyToRemove = default!;
            bool found = false;

            foreach (KeyValuePair<TKey, FrameworkElement> entry in cards)
            {
                if (!ReferenceEquals(entry.Value, card))
                {
                    continue;
                }

                keyToRemove = entry.Key;
                found = true;
                break;
            }

            if (!found)
            {
                return;
            }

            cards.Remove(keyToRemove);
        }
    }

    private void UpdateSelectionVisuals()
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        Brush selectionStrokeBrush =
            (Brush)Application.Current.Resources[
                "AppSelectionStrokeBrush"];
        Brush selectionFillBrush =
            (Brush)Application.Current.Resources[
                "AppSelectionFillBrush"];
        bool scriptStageSelected =
            ViewModel.IsScriptStageAgentTargetSelected;
        bool referenceAssetsStageSelected =
            ViewModel.IsReferenceAssetStageAgentTargetSelected;
        bool shotsStageSelected =
            ViewModel.IsShotStageAgentTargetSelected;
        bool segmentsStageSelected =
            ViewModel.IsSegmentStageAgentTargetSelected;
        ApplyStageSelectionVisual(
            ScriptStageSelectionOutline,
            ScriptStageTitleText,
            SelectScriptStageButton,
            scriptStageSelected,
            "剧本阶段");
        ApplyStageSelectionVisual(
            ReferenceAssetsStageSelectionOutline,
            ReferenceAssetsStageTitleText,
            SelectReferenceAssetsStageButton,
            referenceAssetsStageSelected,
            "参考设定阶段");
        ApplyStageSelectionVisual(
            ShotsStageSelectionOutline,
            ShotsStageTitleText,
            SelectShotsStageButton,
            shotsStageSelected,
            "分镜阶段");
        ApplyStageSelectionVisual(
            SegmentsStageSelectionOutline,
            SegmentsStageTitleText,
            SelectSegmentsStageButton,
            segmentsStageSelected,
            "段落拆分阶段");
        bool scriptSelected =
            ViewModel.SelectedAgentTargetKind ==
                ProjectAgentTargetKind.Script;
        ApplyCardSelectionVisual(
            ScriptCard,
            scriptSelected,
            isRelated: false);
        ScriptSelectButton.Content = scriptSelected ? "已选择" : "选择";
        AutomationProperties.SetName(
            ScriptCard,
            scriptSelected
                ? "剧本卡，已选择为 Agent 当前上下文"
                : "剧本卡");

        foreach ((int shotSequence, FrameworkElement element) in _shotCards)
        {
            if (element is not Border card)
            {
                continue;
            }

            bool isSelected =
                ViewModel.IsShotAgentTargetSelected(shotSequence);
            bool isRelated =
                ViewModel.IsShotRelatedToSelectedReferenceAsset(
                    shotSequence);
            ApplyCardSelectionVisual(card, isSelected, isRelated);
            AutomationProperties.SetName(
                card,
                $"镜头 {shotSequence:00}" +
                (isSelected
                    ? "，已选择为 Agent 当前上下文"
                    : isRelated
                        ? "，与所选参考设定相关"
                        : string.Empty));
        }

        foreach ((Guid assetId, FrameworkElement element) in
                 _referenceAssetCards)
        {
            if (element is not Border card)
            {
                continue;
            }

            ReferenceAssetPromptItemViewModel? asset =
                ViewModel.ReferenceAssets.FirstOrDefault(
                    item => item.Id == assetId);
            bool isSelected =
                ViewModel.IsReferenceAssetAgentTargetSelected(assetId);
            bool isRelated =
                ViewModel.IsReferenceAssetRelatedToSelectedShot(assetId);
            ApplyCardSelectionVisual(card, isSelected, isRelated);
            AutomationProperties.SetName(
                card,
                (asset?.CardTitle ?? "参考设定卡") +
                (isSelected
                    ? "，已选择为 Agent 当前上下文"
                    : isRelated
                        ? "，与所选镜头相关"
                        : string.Empty));
        }

        foreach ((Guid segmentId, FrameworkElement element) in
                 _segmentCards)
        {
            if (element is not Border card)
            {
                continue;
            }

            SegmentDraftItemViewModel? segment = ViewModel.Segments
                .FirstOrDefault(item => item.Id == segmentId);
            bool isSelected =
                ViewModel.IsSegmentAgentTargetSelected(segmentId);
            ApplyCardSelectionVisual(card, isSelected, isRelated: false);
            AutomationProperties.SetName(
                card,
                (segment?.CardTitle ?? "段落卡") +
                (isSelected
                    ? "，已选择为 Agent 当前上下文"
                    : string.Empty));
        }

        void ApplyCardSelectionVisual(
            Border card,
            bool isSelected,
            bool isRelated)
        {
            card.BorderThickness = new Thickness(2);
            card.Opacity = 1;

            if (isSelected)
            {
                card.BorderBrush = selectionStrokeBrush;
                card.Background = selectionFillBrush;
                return;
            }

            card.ClearValue(Border.BackgroundProperty);

            if (isRelated)
            {
                card.BorderBrush = selectionStrokeBrush;
                return;
            }

            card.ClearValue(Border.BorderBrushProperty);
        }

        void ApplyStageSelectionVisual(
            Microsoft.UI.Xaml.Shapes.Rectangle outline,
            TextBlock title,
            Button button,
            bool isSelected,
            string stageName)
        {
            outline.Stroke = isSelected
                ? selectionStrokeBrush
                : (Brush)Application.Current.Resources[
                    "CanvasStageGroupStrokeBrush"];
            outline.StrokeThickness = isSelected ? 2 : 1;
            outline.Opacity = isSelected ? 1 : 0.72;
            outline.Fill = isSelected ? selectionFillBrush : null;
            button.Content = isSelected ? "已选择整个阶段" : "选择整个阶段";
            AutomationProperties.SetName(
                button,
                isSelected
                    ? $"{stageName}，已选择为 Agent 当前上下文"
                    : $"选择整个{stageName}供 Agent 修订");

            if (isSelected)
            {
                title.Foreground = selectionStrokeBrush;
            }
            else
            {
                title.ClearValue(TextBlock.ForegroundProperty);
            }
        }
    }

    private static ReferenceAssetPromptItemViewModel? GetReferenceAsset(
        object? dataContext)
    {
        return dataContext switch
        {
            ReferenceAssetPromptItemViewModel asset => asset,
            ShotReferenceAssetOccurrenceViewModel occurrence =>
                occurrence.Asset,
            _ => null
        };
    }

    private void WorkflowScrollViewer_ViewChanged(
        object sender,
        ScrollViewerViewChangedEventArgs e)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        UpdateViewportHud();
        QueueCanvasDotGridRefresh();
    }

    private void QueueCanvasDotGridRefresh()
    {
        if (_isDisposed ||
            !_isInVisualTree ||
            CanvasDotGridLayer.Visibility != Visibility.Visible ||
            _canvasDotGridRefreshTimer is null)
        {
            return;
        }

        _isCanvasDotGridRefreshPending = true;

        if (_isCanvasDotGridTimerRunning)
        {
            return;
        }

        _isCanvasDotGridTimerRunning = true;
        _canvasDotGridRefreshTimer.Start();
    }

    private void CanvasDotGridRefreshTimer_Tick(
        DispatcherQueueTimer sender,
        object args)
    {
        if (IsXamlTeardownGateActive)
        {
            sender.Stop();
            _isCanvasDotGridRefreshPending = false;
            _isCanvasDotGridTimerRunning = false;
            return;
        }

        if (!_isInVisualTree ||
            CanvasDotGridLayer.Visibility != Visibility.Visible)
        {
            sender.Stop();
            _isCanvasDotGridRefreshPending = false;
            _isCanvasDotGridTimerRunning = false;
            ClearCanvasDotGrid();
            return;
        }

        if (!_isCanvasDotGridRefreshPending)
        {
            sender.Stop();
            _isCanvasDotGridTimerRunning = false;
            return;
        }

        _isCanvasDotGridRefreshPending = false;
        UpdateCanvasDotGrid();
    }

    private void UpdateCanvasDotGrid()
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        double viewportWidth = CanvasDotGridLayer.ActualWidth;
        double viewportHeight = CanvasDotGridLayer.ActualHeight;

        if (viewportWidth <= 1 || viewportHeight <= 1)
        {
            ClearCanvasDotGrid();
            return;
        }

        double zoom = Math.Max(
            MinimumCanvasZoom,
            WorkflowScrollViewer.ZoomFactor);
        double screenSpacing = CanvasDotBaseSpacing * zoom;

        while (screenSpacing < CanvasDotMinimumViewportSpacing)
        {
            screenSpacing *= 2;
        }

        double phaseX = PositiveModulo(
            -WorkflowScrollViewer.HorizontalOffset,
            screenSpacing);
        double phaseY = PositiveModulo(
            -WorkflowScrollViewer.VerticalOffset,
            screenSpacing);
        double fadeDistance = Math.Min(
            CanvasDotMaximumFadeDistance,
            Math.Max(72, Math.Min(viewportWidth, viewportHeight) * 0.22));

        GeometryGroup[] groups =
        {
            new(),
            new(),
            new(),
            new()
        };

        for (double y = phaseY; y <= viewportHeight; y += screenSpacing)
        {
            for (double x = phaseX; x <= viewportWidth; x += screenSpacing)
            {
                double edgeDistance = Math.Min(
                    Math.Min(x, viewportWidth - x),
                    Math.Min(y, viewportHeight - y));
                double normalized = Math.Clamp(
                    edgeDistance / fadeDistance,
                    0,
                    1);
                double fade = normalized * normalized * (3 - 2 * normalized);

                if (fade < 0.08)
                {
                    continue;
                }

                int bucket = fade switch
                {
                    < 0.3 => 0,
                    < 0.55 => 1,
                    < 0.8 => 2,
                    _ => 3
                };
                groups[bucket].Children.Add(new EllipseGeometry
                {
                    Center = new Point(x, y),
                    RadiusX = CanvasDotRadius,
                    RadiusY = CanvasDotRadius
                });
            }
        }

        CanvasDotGridFaintPath.Data = groups[0];
        CanvasDotGridLowPath.Data = groups[1];
        CanvasDotGridMediumPath.Data = groups[2];
        CanvasDotGridStrongPath.Data = groups[3];
    }

    private void ClearCanvasDotGrid()
    {
        CanvasDotGridFaintPath.Data = null;
        CanvasDotGridLowPath.Data = null;
        CanvasDotGridMediumPath.Data = null;
        CanvasDotGridStrongPath.Data = null;
    }

    private static double PositiveModulo(double value, double divisor)
    {
        double result = value % divisor;
        return result < 0 ? result + divisor : result;
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        SetCanvasZoom(WorkflowScrollViewer.ZoomFactor / CanvasZoomStep);
    }

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e)
    {
        ResetCanvasViewport();
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        SetCanvasZoom(WorkflowScrollViewer.ZoomFactor * CanvasZoomStep);
    }

    private void FitAllButton_Click(object sender, RoutedEventArgs e)
    {
        FitAllWorkflowContent();
    }

    private void FitAllKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        FitAllWorkflowContent();
        args.Handled = true;
    }

    private void ResetZoomKeyboardAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        ResetCanvasViewport();
        args.Handled = true;
    }

    private void ResetCanvasViewport()
    {
        if (_isDisposed)
        {
            return;
        }

        WorkflowScrollViewer.ChangeView(
            0,
            0,
            DefaultCanvasZoom,
            false);
        UpdateViewportHud();
    }

    private void SetCanvasZoom(float requestedZoom)
    {
        Point viewportCenter = new(
            WorkflowScrollViewer.ActualWidth / 2,
            WorkflowScrollViewer.ActualHeight / 2);
        ZoomCanvasAt(viewportCenter, requestedZoom);
    }

    private void ZoomCanvasAt(Point viewportPoint, float requestedZoom)
    {
        if (_isDisposed ||
            WorkflowScrollViewer.ActualWidth <= 0 ||
            WorkflowScrollViewer.ActualHeight <= 0)
        {
            return;
        }

        float oldZoom = Math.Max(
            MinimumCanvasZoom,
            WorkflowScrollViewer.ZoomFactor);
        float newZoom = Math.Clamp(
            requestedZoom,
            MinimumCanvasZoom,
            MaximumCanvasZoom);

        if (Math.Abs(newZoom - oldZoom) < 0.001f)
        {
            return;
        }

        double contentX =
            (WorkflowScrollViewer.HorizontalOffset + viewportPoint.X) /
            oldZoom;
        double contentY =
            (WorkflowScrollViewer.VerticalOffset + viewportPoint.Y) /
            oldZoom;
        double targetHorizontalOffset =
            contentX * newZoom - viewportPoint.X;
        double targetVerticalOffset =
            contentY * newZoom - viewportPoint.Y;

        WorkflowScrollViewer.ChangeView(
            Math.Max(0, targetHorizontalOffset),
            Math.Max(0, targetVerticalOffset),
            newZoom,
            true);
        UpdateViewportHud();
    }

    private void QueueInitialHorizontalFit()
    {
        if (_isDisposed ||
            !_isInVisualTree ||
            _hasAppliedInitialHorizontalFit ||
            _isInitialHorizontalFitQueued ||
            !ViewModel.IsLoaded ||
            !ViewModel.HasShots)
        {
            return;
        }

        _isInitialHorizontalFitQueued = true;
        bool queued = DispatcherQueue.TryEnqueue(() =>
        {
            _isInitialHorizontalFitQueued = false;

            if (_isDisposed ||
                !_isInVisualTree ||
                _hasAppliedInitialHorizontalFit ||
                !ViewModel.IsLoaded ||
                !ViewModel.HasShots)
            {
                return;
            }

            WorkbenchContentHost.UpdateLayout();
            _hasAppliedInitialHorizontalFit =
                FitWorkflowStagesHorizontally();
        });

        if (!queued)
        {
            _isInitialHorizontalFitQueued = false;
        }
    }

    private bool FitWorkflowStagesHorizontally()
    {
        if (_isDisposed ||
            WorkflowScrollViewer.ActualWidth <= 0 ||
            WorkflowStack.ActualWidth <= 0)
        {
            return false;
        }

        double contentWidth =
            WorkflowStack.ActualWidth +
            WorkflowStack.Margin.Left +
            WorkflowStack.Margin.Right;
        double horizontalZoom =
            WorkflowScrollViewer.ActualWidth / contentWidth;
        float zoom = Math.Clamp(
            (float)Math.Min(DefaultCanvasZoom, horizontalZoom),
            MinimumCanvasZoom,
            MaximumCanvasZoom);

        WorkflowScrollViewer.ChangeView(0, 0, zoom, false);
        UpdateViewportHud();
        return true;
    }

    private void FitAllWorkflowContent()
    {
        if (_isDisposed ||
            WorkflowScrollViewer.ActualWidth <= 0 ||
            WorkflowScrollViewer.ActualHeight <= 0 ||
            WorkflowStack.ActualWidth <= 0 ||
            WorkflowStack.ActualHeight <= 0)
        {
            return;
        }

        double contentWidth =
            WorkflowStack.ActualWidth +
            WorkflowStack.Margin.Left +
            WorkflowStack.Margin.Right;
        double contentHeight =
            WorkflowStack.ActualHeight +
            WorkflowStack.Margin.Top +
            WorkflowStack.Margin.Bottom;
        double horizontalZoom =
            WorkflowScrollViewer.ActualWidth / contentWidth;
        double verticalZoom =
            WorkflowScrollViewer.ActualHeight / contentHeight;
        float zoom = Math.Clamp(
            (float)Math.Min(horizontalZoom, verticalZoom),
            MinimumCanvasZoom,
            MaximumCanvasZoom);

        WorkflowScrollViewer.ChangeView(0, 0, zoom, false);
        UpdateViewportHud();
    }

    private void UpdateViewportHud()
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        int zoomPercent = (int)Math.Round(
            WorkflowScrollViewer.ZoomFactor * 100);
        ZoomResetButton.Content = $"{zoomPercent}%";
        AutomationProperties.SetName(
            ZoomResetButton,
            $"当前缩放 {zoomPercent}%，恢复百分之百");
        ZoomOutButton.IsEnabled =
            WorkflowScrollViewer.ZoomFactor > MinimumCanvasZoom + 0.001f;
        ZoomInButton.IsEnabled =
            WorkflowScrollViewer.ZoomFactor < MaximumCanvasZoom - 0.001f;
    }

    private void WorkflowScrollViewer_PointerWheelChanged(
        object sender,
        PointerRoutedEventArgs e)
    {
        bool controlPressed =
            (e.KeyModifiers & VirtualKeyModifiers.Control) != 0;

        if (!controlPressed &&
            (e.Handled ||
             IsScrollableInteractionTarget(
                 e.OriginalSource as DependencyObject)))
        {
            return;
        }

        int wheelDelta = e.GetCurrentPoint(
            WorkflowScrollViewer).Properties.MouseWheelDelta;

        if (wheelDelta == 0)
        {
            return;
        }

        float requestedZoom = wheelDelta > 0
            ? WorkflowScrollViewer.ZoomFactor * CanvasZoomStep
            : WorkflowScrollViewer.ZoomFactor / CanvasZoomStep;
        Point viewportPoint = e.GetCurrentPoint(
            WorkflowScrollViewer).Position;
        ZoomCanvasAt(viewportPoint, requestedZoom);
        e.Handled = true;
    }

    private void WorkflowScrollViewer_PointerPressed(
        object sender,
        PointerRoutedEventArgs e)
    {
        var currentPoint = e.GetCurrentPoint(WorkflowScrollViewer);
        bool beginPan =
            currentPoint.Properties.IsMiddleButtonPressed ||
            (_isSpacePanKeyDown &&
             currentPoint.Properties.IsLeftButtonPressed);

        if (!beginPan || !WorkflowScrollViewer.CapturePointer(e.Pointer))
        {
            return;
        }

        _isPanning = true;
        _panningPointerId = e.Pointer.PointerId;
        _panStartPoint = currentPoint.Position;
        _panStartHorizontalOffset = WorkflowScrollViewer.HorizontalOffset;
        _panStartVerticalOffset = WorkflowScrollViewer.VerticalOffset;
        WorkflowScrollViewer.Focus(FocusState.Pointer);
        e.Handled = true;
    }

    private void WorkflowScrollViewer_PointerMoved(
        object sender,
        PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer.PointerId != _panningPointerId)
        {
            return;
        }

        Point position = e.GetCurrentPoint(WorkflowScrollViewer).Position;
        double deltaX = position.X - _panStartPoint.X;
        double deltaY = position.Y - _panStartPoint.Y;
        WorkflowScrollViewer.ChangeView(
            Math.Max(0, _panStartHorizontalOffset - deltaX),
            Math.Max(0, _panStartVerticalOffset - deltaY),
            null,
            true);
        e.Handled = true;
    }

    private void WorkflowScrollViewer_PointerReleased(
        object sender,
        PointerRoutedEventArgs e)
    {
        EndCanvasPan(e);
    }

    private void WorkflowScrollViewer_PointerCanceled(
        object sender,
        PointerRoutedEventArgs e)
    {
        EndCanvasPan(e);
    }

    private void WorkflowScrollViewer_PointerCaptureLost(
        object sender,
        PointerRoutedEventArgs e)
    {
        _isPanning = false;
    }

    private void EndCanvasPan(PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer.PointerId != _panningPointerId)
        {
            return;
        }

        _isPanning = false;
        WorkflowScrollViewer.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void WorkflowScrollViewer_KeyDown(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space &&
            !IsScrollableInteractionTarget(
                e.OriginalSource as DependencyObject))
        {
            _isSpacePanKeyDown = true;
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Add)
        {
            SetCanvasZoom(
                WorkflowScrollViewer.ZoomFactor * CanvasZoomStep);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Subtract)
        {
            SetCanvasZoom(
                WorkflowScrollViewer.ZoomFactor / CanvasZoomStep);
            e.Handled = true;
        }
    }

    private void WorkflowScrollViewer_KeyUp(
        object sender,
        KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Space)
        {
            _isSpacePanKeyDown = false;
            e.Handled = true;
        }
    }

    private static bool IsScrollableInteractionTarget(
        DependencyObject? source)
    {
        DependencyObject? current = source;

        while (current is not null)
        {
            if (current is
                TextBox or
                RichEditBox or
                ComboBox or
                ListViewBase or
                Button)
            {
                return true;
            }

            if (current is ScrollViewer scrollViewer &&
                scrollViewer.Name != "WorkflowScrollViewer")
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static bool IsDescendantOf(
        DependencyObject? candidate,
        DependencyObject ancestor)
    {
        DependencyObject? current = candidate;

        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private void ViewModel_ExecutionSelectionChanged(
        object? sender,
        EventArgs e)
    {
        if (!_isDisposed)
        {
            ExecutionSelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ViewModel_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        if (e.PropertyName == nameof(
                ProjectWorkbenchViewModel.ActiveAgentProposalExpiresAtUtc))
        {
            ScheduleAgentProposalExpiration();
        }

        UpdateVisualState();
    }

    private void ScheduleAgentProposalExpiration()
    {
        DispatcherQueueTimer? timer = _proposalExpirationTimer;
        timer?.Stop();

        if (IsXamlTeardownGateActive ||
            timer is null ||
            ViewModel.ActiveAgentProposalExpiresAtUtc is not
                DateTimeOffset expiresAtUtc)
        {
            return;
        }

        TimeSpan remaining = expiresAtUtc - DateTimeOffset.UtcNow;
        timer.Interval = remaining > TimeSpan.Zero
            ? remaining
            : TimeSpan.FromMilliseconds(1);
        timer.Start();
    }

    private void ProposalExpirationTimer_Tick(
        DispatcherQueueTimer sender,
        object args)
    {
        sender.Stop();

        if (IsXamlTeardownGateActive)
        {
            return;
        }

        ViewModel.RefreshAgentProposalExpirationState();

        if (!ViewModel.IsActiveAgentProposalExpired)
        {
            ScheduleAgentProposalExpiration();
        }
    }

    private async Task ExecuteOperationAsync(
        Func<CancellationToken, Task<bool>> operation,
        FrameworkElement successViewportTarget,
        TextBox? successFocusTarget = null)
    {
        if (_isDisposed || !ViewModel.IsInteractionEnabled)
        {
            return;
        }

        try
        {
            bool succeeded = await operation(_lifetimeCancellation.Token);

            if (IsXamlTeardownGateActive)
            {
                return;
            }

            UpdateVisualState();

            if (succeeded)
            {
                QueueBringIntoViewAndFocus(
                    successViewportTarget,
                    successFocusTarget);
            }
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!_isDisposed)
            {
                ViewModel.ReportLifecycleTransitionFailure(
                    "暂时无法完成工作台操作，请稍后重试。");
                UpdateVisualState();
            }
        }
    }

    private void UpdateVisualState()
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        bool showLoading =
            !ViewModel.IsLoaded &&
            (ViewModel.IsBusy || !ViewModel.HasError);
        bool showLoadFailure =
            !ViewModel.IsLoaded &&
            !ViewModel.IsBusy &&
            ViewModel.HasError;
        bool showWorkflow = ViewModel.IsLoaded && ViewModel.HasScript;
        bool isInitialStage = ViewModel.IsInitialStage;
        bool initialStageChanged = _wasInitialStage != isInitialStage;

        if (initialStageChanged)
        {
            double visibleWidth = GetVisibleWorkbenchWidth();

            if (isInitialStage)
            {
                _isAgentPanelExpanded = false;
                _wasAgentPanelOverlay = IsAgentPanelOverlay(visibleWidth);
            }
            else if (!IsAgentPanelOverlay(visibleWidth))
            {
                _isAgentPanelExpanded = _agentPanelPreferredExpanded;
            }

            _wasInitialStage = isInitialStage;
        }

        SetVisible(LoadingPanel, showLoading);
        SetVisible(LoadFailurePanel, showLoadFailure);
        SetVisible(InitialComposerPanel, isInitialStage);
        SetVisible(CanvasDotGridLayer, showWorkflow);
        SetVisible(WorkflowScrollViewer, showWorkflow);
        SetVisible(ViewportHud, showWorkflow);

        if (!showWorkflow)
        {
            ClearCanvasDotGrid();
        }
        SetVisible(ScriptCard, ViewModel.HasScript);
        SetVisible(
            ScriptToReferenceAssetsStageConnector,
            ViewModel.HasReferenceAssets);
        SetVisible(ShotsStage, ViewModel.HasShots);
        SetVisible(SegmentsStage, ViewModel.HasSegments);
        SetVisible(
            ReferenceAssetsToShotsStageConnector,
            ViewModel.HasShots);
        SetVisible(
            ShotsToSegmentsStageConnector,
            ViewModel.HasSegments);
        SetVisible(ReferenceAssetsStage, ViewModel.HasReferenceAssets);
        SetVisible(ScriptActionsPanel, ViewModel.ShowScriptActions);
        SetVisible(ScriptReopenButton, ViewModel.ShowScriptReopen);
        SetVisible(
            ReferenceAssetsReopenButton,
            ViewModel.ShowReferenceAssetsReopen);
        SetVisible(ShotsReopenButton, ViewModel.ShowShotsReopen);
        SetVisible(
            ReferenceAssetsStageHeader,
            ViewModel.HasReferenceAssets);
        SetVisible(
            ReferenceAssetCardsGroup,
            ViewModel.IsReferenceAssetsEmpty ||
            (ViewModel.HasReferenceAssets &&
             ViewModel.ReferenceAssets.Count > 0));
        SetVisible(
            ReferenceAssetsEmptyState,
            ViewModel.IsReferenceAssetsEmpty);
        SetVisible(ShotLanesItemsControl, ViewModel.HasShots);
        SetVisible(SegmentsItemsControl, ViewModel.HasSegments);
        SetVisible(
            ReferenceAssetsItemsControl,
            ViewModel.HasReferenceAssets &&
            ViewModel.ReferenceAssets.Count > 0);
        SetVisible(
            ConfirmReferenceAssetsButton,
            ViewModel.ShowReferenceAssetActions);
        SetVisible(
            ShotActionsPanel,
            ViewModel.ShowShotActions);
        SetVisible(BusyPanel, ViewModel.IsBusy);
        SetVisible(SavePanel, ViewModel.IsLoaded);
        SetVisible(
            DurationValidationText,
            ViewModel.HasDurationValidationError);
        SetVisible(
            VideoGenerationMaxDurationValidationText,
            ViewModel.HasVideoGenerationMaxDurationValidationError);

        RetryLoadButton.IsEnabled = ViewModel.IsInteractionEnabled;
        AutomationProperties.SetName(
            RootGrid,
            $"项目工作台：{ViewModel.ProjectName}");
        AutomationProperties.SetName(
            BusyProgressRing,
            ViewModel.BusyStatusText);
        AutomationProperties.SetName(
            SaveStatusText,
            ViewModel.SaveStatusText);
        AutomationProperties.SetName(
            SaveProgressRing,
            ViewModel.SaveStatusText);
        UpdateWorkflowListAutomationNames();

        SetVisible(
            AgentSelectedContextPanel,
            !isInitialStage && ViewModel.HasAgentTarget);
        SetVisible(
            AgentNoSelectionText,
            !isInitialStage && !ViewModel.HasAgentTarget);
        SetVisible(BriefAgentGuidance, isInitialStage);
        SetVisible(AgentContextSection, !isInitialStage);
        bool showLockedAgentTarget =
            !isInitialStage && ViewModel.IsSelectedAgentTargetLocked;
        SetVisible(AgentTargetLockedPanel, showLockedAgentTarget);
        SetVisible(
            AgentScriptReopenButton,
            showLockedAgentTarget && ViewModel.ShowAgentScriptReopen);
        SetVisible(
            AgentReferenceAssetsReopenButton,
            showLockedAgentTarget &&
                ViewModel.ShowAgentReferenceAssetsReopen);
        SetVisible(
            AgentShotsReopenButton,
            showLockedAgentTarget && ViewModel.ShowAgentShotsReopen);
        SetVisible(AgentHistorySection, !isInitialStage);
        SetVisible(AgentComposerSection, !isInitialStage);
        SetVisible(
            AgentProposalPanel,
            !isInitialStage && ViewModel.HasActiveAgentProposal);
        SetVisible(
            AgentProposalWarningText,
            !string.IsNullOrWhiteSpace(
                ViewModel.AgentProposalWarningText));
        SetVisible(
            AgentHistoryEmptyState,
            !ViewModel.HasAgentConversation);
        SetVisible(
            AgentHistoryItemsControl,
            ViewModel.HasAgentConversation);
        AutomationProperties.SetName(
            AgentPanel,
            $"{ViewModel.AgentPanelTitle} 面板，" +
            $"{ViewModel.AgentServiceStatusText}，{ViewModel.AgentTargetLabel}");
        AutomationProperties.SetName(
            AgentServiceDetailText,
            ViewModel.AgentServiceStatusDetail);
        UpdateAgentServiceAttentionAppearance();
        AutomationProperties.SetName(
            AgentTargetLockedPanel,
            $"{ViewModel.AgentTargetLockTitle}。" +
            $"{ViewModel.AgentTargetLockDescription} " +
            $"{ViewModel.AgentTargetReopenImpactText}");
        AutomationProperties.SetHelpText(
            AgentInstructionTextBox,
            ViewModel.IsSelectedAgentTargetLocked
                ? "当前上下文已锁定。请先使用上方重新编辑操作；当前选择和未发送文字会保留。"
                : "选择卡片后输入要求，按 Ctrl+Enter 发送");

        UpdateSelectionVisuals();
        UpdateSaveFeedback();
        UpdateFeedback();
        UpdateAgentFeedback();
        UpdateViewportHud();

        if (showWorkflow)
        {
            QueueCanvasDotGridRefresh();
        }

        if (initialStageChanged)
        {
            ApplyAgentPanelLayout(GetVisibleWorkbenchWidth());
        }

        QueueInitialHorizontalFit();
    }

    private void UpdateAgentServiceAttentionAppearance()
    {
        bool needsAttention = ViewModel.AgentServiceState is
            ProjectAgentPanelServiceState.ReadyUnverified or
            ProjectAgentPanelServiceState.NotConfigured or
            ProjectAgentPanelServiceState.ConfigurationUnavailable;
        Brush background = (Brush)Application.Current.Resources[
            needsAttention
                ? "WarningSurfaceBrush"
                : "AppSubtleFillBrush"];
        Brush titleBrush = (Brush)Application.Current.Resources[
            needsAttention
                ? "WarningBrush"
                : "PrimaryBrush"];

        AgentServiceStatePanel.Background = background;
        AgentServiceStateTitleText.Foreground = titleBrush;

        if (needsAttention)
        {
            AgentServiceStatePanel.BorderBrush =
                (Brush)Application.Current.Resources[
                    "WarningStrokeBrush"];
            AgentServiceStatePanel.BorderThickness = new Thickness(1);
        }
        else
        {
            AgentServiceStatePanel.BorderBrush = null;
            AgentServiceStatePanel.BorderThickness = new Thickness(0);
        }
    }

    private void UpdateWorkflowListAutomationNames()
    {
        AutomationProperties.SetName(
            ShotLanesItemsControl,
            $"分镜列表，共 {ViewModel.Shots.Count} 个镜头");
        AutomationProperties.SetName(
            ReferenceAssetsItemsControl,
            $"唯一参考设定列表，共 {ViewModel.ReferenceAssets.Count} 项");
        AutomationProperties.SetName(
            SegmentsItemsControl,
            $"段落拆分列表，共 {ViewModel.Segments.Count} 段");
    }

    private void UpdateSaveFeedback()
    {
        if (!ViewModel.HasSaveError)
        {
            SaveFeedbackInfoBar.IsOpen = false;
            return;
        }

        SaveFeedbackInfoBar.Message = ViewModel.SaveErrorMessage;
        AutomationProperties.SetName(
            SaveFeedbackInfoBar,
            $"项目草稿尚未保存：{ViewModel.SaveErrorMessage}");
        SaveFeedbackInfoBar.IsOpen = true;
    }

    private void UpdateFeedback()
    {
        if (!ViewModel.HasError)
        {
            FeedbackInfoBar.IsOpen = false;
            return;
        }

        FeedbackInfoBar.Severity = ViewModel.NeedsProviderConfiguration
            ? InfoBarSeverity.Warning
            : InfoBarSeverity.Error;
        FeedbackInfoBar.Title = ViewModel.ErrorTitle;
        FeedbackInfoBar.Message = ViewModel.ErrorMessage;
        AutomationProperties.SetName(
            FeedbackInfoBar,
            $"{ViewModel.ErrorTitle}：{ViewModel.ErrorMessage}");
        FeedbackInfoBar.IsOpen = true;
    }

    private void UpdateAgentFeedback()
    {
        if (!ViewModel.HasAgentPanelError)
        {
            AgentFeedbackInfoBar.IsOpen = false;
            return;
        }

        AgentFeedbackInfoBar.Severity =
            ViewModel.AgentServiceState is
                ProjectAgentPanelServiceState.NotConfigured or
                ProjectAgentPanelServiceState.ConfigurationUnavailable
                ? InfoBarSeverity.Warning
                : InfoBarSeverity.Error;
        AgentFeedbackInfoBar.Message = ViewModel.AgentErrorMessage;
        AutomationProperties.SetName(
            AgentFeedbackInfoBar,
            $"Agent 操作未完成：{ViewModel.AgentErrorMessage}");
        AgentFeedbackInfoBar.IsOpen = true;
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (IsXamlTeardownGateActive)
        {
            return;
        }

        if (double.IsNaN(width) ||
            double.IsInfinity(width) ||
            width <= 0)
        {
            width = MediumWidth;
        }

        if (width < NarrowWidth)
        {
            HeaderGrid.Padding = new Thickness(68, 12, 14, 12);
            HeaderGrid.ColumnSpacing = 10;
            ProjectTitleText.FontSize = 22;
            ExecutionSelectorButton.MaxWidth = 148;
            ExecutionSelectorButton.Padding = new Thickness(10, 0, 10, 0);
            ExecutionSelectorPrimaryText.MaxWidth = 108;
            ExecutionSelectorSecondaryText.MaxWidth = 108;
            SetVisible(ExecutionSelectorSecondaryText, false);
            BusyStatusText.MaxWidth = 132;
            SaveStatusText.MaxWidth = 112;
            FeedbackPanel.Margin = new Thickness(14, 10, 14, 0);
            WorkflowStack.Margin = new Thickness(16, 18, 16, 122);
        }
        else if (width < MediumWidth)
        {
            HeaderGrid.Padding = new Thickness(22, 14, 22, 14);
            HeaderGrid.ColumnSpacing = 12;
            ProjectTitleText.FontSize = 24;
            ExecutionSelectorButton.MaxWidth = 220;
            ExecutionSelectorButton.Padding = new Thickness(12, 0, 12, 0);
            ExecutionSelectorPrimaryText.MaxWidth = 178;
            ExecutionSelectorSecondaryText.MaxWidth = 178;
            SetVisible(ExecutionSelectorSecondaryText, true);
            BusyStatusText.MaxWidth = 190;
            SaveStatusText.MaxWidth = 170;
            FeedbackPanel.Margin = new Thickness(22, 11, 22, 0);
            WorkflowStack.Margin = new Thickness(24, 22, 24, 126);
        }
        else
        {
            HeaderGrid.Padding = new Thickness(28, 16, 28, 16);
            HeaderGrid.ColumnSpacing = 14;
            ProjectTitleText.FontSize = 25;
            ExecutionSelectorButton.MaxWidth = 280;
            ExecutionSelectorButton.Padding = new Thickness(12, 0, 12, 0);
            ExecutionSelectorPrimaryText.MaxWidth = 238;
            ExecutionSelectorSecondaryText.MaxWidth = 238;
            SetVisible(ExecutionSelectorSecondaryText, true);
            BusyStatusText.MaxWidth = 240;
            SaveStatusText.MaxWidth = 220;
            FeedbackPanel.Margin = new Thickness(24, 12, 24, 0);
            WorkflowStack.Margin = new Thickness(28, 24, 28, 132);
        }

        ApplyAgentPanelLayout(width);
    }

    private void ApplyAgentPanelLayout(double width)
    {
        if (!IsValidLayoutWidth(width))
        {
            width = MediumWidth;
        }

        bool focusWasInAgentPanel =
            AgentPanel.Visibility == Visibility.Visible &&
            IsFocusWithinAgentPanel();
        bool isOverlay = IsAgentPanelOverlay(width);
        bool isNarrow = width < NarrowWidth;

        if (_wasAgentPanelOverlay != isOverlay)
        {
            _isAgentPanelExpanded = isOverlay
                ? false
                : _agentPanelPreferredExpanded;
            _wasAgentPanelOverlay = isOverlay;
        }

        if (_wasNarrowLayout != isNarrow)
        {
            if (isNarrow)
            {
                _isAgentPanelExpanded = false;
            }

            _wasNarrowLayout = isNarrow;
        }

        CancelAgentPanelTransition();

        if (_isAgentPanelExpanded)
        {
            PrepareExpandedAgentPanelLayout(width, isOverlay);
            AppMotion.SetVisualState(AgentPanel, 1);
            AgentPanel.IsHitTestVisible = true;
        }
        else
        {
            if (focusWasInAgentPanel)
            {
                AgentPanelToggleButton.Focus(FocusState.Programmatic);
            }

            CommitCollapsedAgentPanelLayout(isOverlay);
        }

        ApplyInitialComposerLayout(width);
        UpdateAgentPanelTogglePresentation();
    }

    private void ApplyInitialComposerLayout(double width)
    {
        if (!IsValidLayoutWidth(width))
        {
            width = MediumWidth;
        }

        bool useCompactFooter =
            ViewModel.IsInitialStage &&
            (width < NarrowWidth ||
                (_isAgentPanelExpanded &&
                    !IsAgentPanelOverlay(width)));

        SetVisible(InitialComposerGuidance, !useCompactFooter);
        SetVisible(
            InitialComposerCompactShortcutText,
            useCompactFooter);

        InitialBriefTextBox.MinHeight = useCompactFooter ? 88 : 96;
        InitialComposerContent.Spacing = useCompactFooter ? 14 : 16;

        if (useCompactFooter)
        {
            double horizontalMargin = width < NarrowWidth ? 16 : 20;
            InitialComposerContent.Margin = new Thickness(
                horizontalMargin,
                20,
                horizontalMargin,
                20);
        }
        else if (width < MediumWidth)
        {
            InitialComposerContent.Margin = new Thickness(24);
        }
        else
        {
            InitialComposerContent.Margin =
                new Thickness(24, 32, 24, 32);
        }
    }

    private void PrepareExpandedAgentPanelLayout(
        double width,
        bool isOverlay)
    {
        Grid.SetColumn(AgentPanel, isOverlay ? 0 : 1);

        double desiredPanelWidth = isOverlay
            ? AgentPanelOverlayExpandedWidth
            : ViewModel.IsInitialStage && width < AgentPanelOverlayWidth
                ? AgentPanelOverlayExpandedWidth
                : AgentPanelExpandedWidth;

        if (isOverlay)
        {
            double horizontalMargin = Math.Min(12, width / 2);
            double availablePanelWidth = Math.Max(
                0,
                width - (horizontalMargin * 2));
            double panelWidth = Math.Min(
                desiredPanelWidth,
                availablePanelWidth);
            double panelLeft = Math.Max(
                0,
                width - horizontalMargin - panelWidth);

            AgentPanel.HorizontalAlignment = HorizontalAlignment.Left;
            AgentPanel.Width = panelWidth;
            AgentPanel.Margin = new Thickness(
                panelLeft,
                12,
                0,
                12);
        }
        else
        {
            AgentPanel.HorizontalAlignment = HorizontalAlignment.Right;
            AgentPanel.Width = desiredPanelWidth;
            AgentPanel.Margin = new Thickness(0, 12, 12, 12);
        }

        AgentPanel.Padding = new Thickness(16);
        AgentPanel.IsHitTestVisible = false;
        WorkbenchBodyGrid.ColumnSpacing = isOverlay ? 0 : 12;

        SetVisible(AgentPanel, true);
        SetVisible(AgentPanelExpandedContent, true);
        SetVisible(AgentPanelHeaderText, true);
        SetVisible(AgentPanelHeaderIcon, true);
    }

    private void CommitCollapsedAgentPanelLayout(bool isOverlay)
    {
        Grid.SetColumn(AgentPanel, isOverlay ? 0 : 1);
        AgentPanel.IsHitTestVisible = false;

        SetVisible(AgentPanelExpandedContent, false);
        SetVisible(AgentPanelHeaderText, false);
        SetVisible(AgentPanelHeaderIcon, false);
        SetVisible(AgentPanel, false);

        AgentPanel.Width = 0;
        AgentPanel.Margin = new Thickness(0);
        AgentPanel.Padding = new Thickness(16);
        WorkbenchBodyGrid.ColumnSpacing = 0;
        AppMotion.SetVisualState(AgentPanel, 1);
    }

    private void UpdateAgentPanelTogglePresentation()
    {
        AgentPanelToggleIcon.Glyph = _isAgentPanelExpanded
            ? "\uE76C"
            : "\uE76B";
        string toggleName = _isAgentPanelExpanded
            ? "折叠 Agent 面板"
            : "展开 Agent 面板";

        AutomationProperties.SetName(
            AgentPanelToggleButton,
            toggleName);
        ToolTipService.SetToolTip(
            AgentPanelToggleButton,
            toggleName);
    }

    private bool IsFocusWithinAgentPanel()
    {
        if (XamlRoot is null)
        {
            return false;
        }

        DependencyObject? focused =
            FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;

        while (focused is not null)
        {
            if (ReferenceEquals(focused, AgentPanel))
            {
                return true;
            }

            focused = VisualTreeHelper.GetParent(focused);
        }

        return false;
    }

    private bool IsAgentPanelOverlay(double width)
    {
        if (ViewModel.IsInitialStage && width >= NarrowWidth)
        {
            return false;
        }

        return IsValidLayoutWidth(width) &&
            width < AgentPanelOverlayWidth;
    }

    private static bool IsValidLayoutWidth(double width)
    {
        return !double.IsNaN(width) &&
            !double.IsInfinity(width) &&
            width > 0;
    }

    private void QueueFocusActiveComposer()
    {
        TextBox? target = ViewModel.Stage switch
        {
            ProjectWorkspaceStage.Brief => InitialBriefTextBox,
            ProjectWorkspaceStage.ScriptDraft => ScriptTitleTextBox,
            _ => null
        };

        if (target is not null)
        {
            QueueBringIntoViewAndFocus(target, target);
        }
    }

    private void QueueBringIntoViewAndFocus(
        FrameworkElement viewportTarget,
        TextBox? focusTarget)
    {
        if (!_isInVisualTree || _isDisposed)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed ||
                !_isInVisualTree ||
                viewportTarget.Visibility != Visibility.Visible ||
                (focusTarget is not null && !focusTarget.IsEnabled))
            {
                return;
            }

            viewportTarget.StartBringIntoView(
                new BringIntoViewOptions
                {
                    AnimationDesired = AppMotion.AreAnimationsEnabled,
                    HorizontalAlignmentRatio = 0,
                    VerticalAlignmentRatio = 0
                });
            focusTarget?.Focus(FocusState.Programmatic);
        });
    }

    private static void SetDialogButtonAutomationIds(
        ContentDialog dialog,
        string automationIdPrefix)
    {
        if (dialog.XamlRoot is null)
        {
            return;
        }

        foreach (Microsoft.UI.Xaml.Controls.Primitives.Popup popup in
                 VisualTreeHelper.GetOpenPopupsForXamlRoot(dialog.XamlRoot))
        {
            if (popup.Child is DependencyObject popupRoot)
            {
                SetDialogButtonAutomationIds(
                    popupRoot,
                    automationIdPrefix);
            }
        }
    }

    private static void SetDialogButtonAutomationIds(
        DependencyObject root,
        string automationIdPrefix)
    {
        int childCount = VisualTreeHelper.GetChildrenCount(root);

        for (int index = 0; index < childCount; index++)
        {
            DependencyObject child =
                VisualTreeHelper.GetChild(root, index);

            if (child is Button button)
            {
                string label =
                    button.Content?.ToString() ??
                    AutomationProperties.GetName(button);

                if (string.Equals(
                        label,
                        "清除下游并重新编辑",
                        StringComparison.Ordinal) ||
                    string.Equals(
                        label,
                        "移除图片",
                        StringComparison.Ordinal))
                {
                    AutomationProperties.SetAutomationId(
                        button,
                        $"{automationIdPrefix}.Confirm");
                }
                else if (string.Equals(
                    label,
                    "取消",
                    StringComparison.Ordinal))
                {
                    AutomationProperties.SetAutomationId(
                        button,
                        $"{automationIdPrefix}.Cancel");
                }
            }

            SetDialogButtonAutomationIds(
                child,
                automationIdPrefix);
        }
    }

    private static void SetVisible(UIElement element, bool isVisible)
    {
        element.Visibility = isVisible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(ProjectWorkbenchView));
        }
    }
}


