using AIPromptManager.Storage;
using AIPromptManager.Presentation;
using AIPromptManager.Providers;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace AIPromptManager;

public sealed partial class SettingsWindow : Window
{
    private enum SettingsCloseState
    {
        Open,
        IntentPending,
        TeardownCommitted,
        NativeCloseCommitted,
        NativeTeardownComplete
    }

    private const string ProvidersCategory = "providers";

    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly TaskCompletionSource<bool> _closedCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _destroyingCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly nint _windowHandle;
    private readonly Task _nativeTeardownCompletion;
    private bool _isInitialized;
    private bool _isApplyingNavigation;
    private Task<bool>? _pendingCloseRequest;
    private bool _hasAppliedInitialSize;
    private string _currentCategory = ProvidersCategory;
    private NavigationViewItem? _currentNavigationItem;
    private CancellationTokenSource? _categoryMotionCancellation;
    private bool _hasPlayedRootEntrance;
    private bool _isCategoryMotionReady;
    private int _navigationIntentVersion;
    private readonly IApplicationStorageService _applicationStorageService;
    private bool _isStorageBusy;
    private bool _hasLoadedStorageSnapshot;
    private SettingsCloseState _closeState;

    public SettingsWindow(
        Window ownerWindow,
        IProviderSettingsService providerSettingsService,
        IApplicationStorageService applicationStorageService)
    {
        ArgumentNullException.ThrowIfNull(ownerWindow);
        ArgumentNullException.ThrowIfNull(providerSettingsService);
        ArgumentNullException.ThrowIfNull(applicationStorageService);

        InitializeComponent();
        _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        _nativeTeardownCompletion = ObserveNativeWindowTeardownAsync();
        _applicationStorageService = applicationStorageService;
        ChangeProjectStorageLocationButton.Click +=
            ChangeProjectStorageLocationButton_Click;
        WindowPresentation.BindOwner(this, ownerWindow);
        WindowPresentation.ApplyIcon(this);
        ProviderSettingsView = new Views.SettingsView(providerSettingsService);
        ProviderSettingsHost.Content = ProviderSettingsView;
        ProviderSettingsView.ProvidersChanged +=
            ProviderSettingsView_ProvidersChanged;

        ConfigureTitleBar();
        AppWindow.Closing += SettingsAppWindow_Closing;
        AppWindow.Destroying += SettingsAppWindow_Destroying;
        Closed += SettingsWindow_Closed;
    }

    public event EventHandler? ProvidersChanged;

    public event EventHandler? StorageLocationChanged;

    public Views.SettingsView ProviderSettingsView { get; }

    internal bool IsCloseInProgress =>
        _closeState != SettingsCloseState.Open;

    private bool IsTeardownCommitted =>
        _closeState is SettingsCloseState.TeardownCommitted or
            SettingsCloseState.NativeCloseCommitted or
            SettingsCloseState.NativeTeardownComplete;

    internal bool IsNativeCloseCommitted =>
        _closeState is SettingsCloseState.NativeCloseCommitted or
            SettingsCloseState.NativeTeardownComplete;

    internal Task NativeTeardownCompletion => _nativeTeardownCompletion;

    private bool IsCloseRequestActive => IsCloseInProgress;

    private bool HasActiveSettingsOperation =>
        _isStorageBusy || ProviderSettingsView.HasBlockingInteraction;

    public void ActivateAndBringToFront()
    {
        if (IsCloseRequestActive)
        {
            return;
        }

        WindowPresentation.ActivateAndBringToFront(this);
    }

    public void NavigateToModelServices()
    {
        if (IsCloseRequestActive)
        {
            return;
        }

        if (_currentNavigationItem is null)
        {
            _currentNavigationItem = ProvidersNavigationItem;
            _currentCategory = ProvidersCategory;
            _isApplyingNavigation = true;
            SettingsNavigation.SelectedItem = ProvidersNavigationItem;
            _isApplyingNavigation = false;
            ShowCategory(ProvidersCategory);
            return;
        }

        if (ReferenceEquals(
                _currentNavigationItem,
                ProvidersNavigationItem))
        {
            ShowCategory(ProvidersCategory);
            return;
        }

        SettingsNavigation.SelectedItem = ProvidersNavigationItem;
    }

    public async Task LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (_isInitialized)
        {
            return;
        }

        _isInitialized = true;
        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCancellation.Token);

        Task providerLoad = ProviderSettingsView.LoadAsync(
            linkedCancellation.Token);
        Task storageLoad = LoadApplicationStorageAsync(
            linkedCancellation.Token);
        await Task.WhenAll(providerLoad, storageLoad);
    }

    public async Task<bool> RequestCloseAsync()
    {
        if (_pendingCloseRequest is not null)
        {
            return await _pendingCloseRequest;
        }

        if (IsNativeCloseCommitted)
        {
            return await WaitForNativeWindowTeardownAsync();
        }

        if (_closeState != SettingsCloseState.Open)
        {
            return false;
        }

        if (HasActiveSettingsOperation)
        {
            ShowCloseGuardFeedback();
            return false;
        }

        _closeState = SettingsCloseState.IntentPending;
        ++_navigationIntentVersion;
        ProviderSettingsView.BeginCloseRequest();

        Task<bool> closeTask = CompleteCloseRequestAsync();
        _pendingCloseRequest = closeTask;

        try
        {
            return await closeTask;
        }
        finally
        {
            if (ReferenceEquals(_pendingCloseRequest, closeTask))
            {
                _pendingCloseRequest = null;
            }

            if (_closeState == SettingsCloseState.IntentPending)
            {
                _closeState = SettingsCloseState.Open;
                ProviderSettingsView.EndCloseRequest();
            }
        }
    }

    private async Task<bool> CompleteCloseRequestAsync()
    {
        bool canLeave = await ProviderSettingsView.RequestLeaveAsync(
            suppressEditorMotion: true);

        if (_closeState != SettingsCloseState.IntentPending)
        {
            if (IsNativeCloseCommitted)
            {
                return await WaitForNativeWindowTeardownAsync();
            }

            return false;
        }

        if (!canLeave)
        {
            return false;
        }

        await Task.Yield();

        if (_closeState != SettingsCloseState.IntentPending)
        {
            if (IsNativeCloseCommitted)
            {
                return await WaitForNativeWindowTeardownAsync();
            }

            return false;
        }

        if (HasActiveSettingsOperation)
        {
            ShowCloseGuardFeedback();
            return false;
        }

        canLeave = await ProviderSettingsView.RequestLeaveAsync(
            suppressEditorMotion: true);

        if (_closeState != SettingsCloseState.IntentPending)
        {
            if (IsNativeCloseCommitted)
            {
                return await WaitForNativeWindowTeardownAsync();
            }

            return false;
        }

        if (!canLeave ||
            HasActiveSettingsOperation ||
            ProviderSettingsView.HasUnsavedChanges)
        {
            if (canLeave)
            {
                ShowCloseGuardFeedback();
            }

            return false;
        }

        if (!PrepareForWindowClose())
        {
            return false;
        }

        Close();
        return await WaitForNativeWindowTeardownAsync();
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (IsTeardownCommitted)
        {
            return;
        }

        if (!_hasAppliedInitialSize)
        {
            _hasAppliedInitialSize = true;
            ResizeForDpi(1120, 760);
        }

        ApplyNavigationLayout(RootGrid.ActualWidth);

        if (_currentNavigationItem is null)
        {
            _currentNavigationItem = ProvidersNavigationItem;
            _isApplyingNavigation = true;
            SettingsNavigation.SelectedItem = ProvidersNavigationItem;
            _isApplyingNavigation = false;
            ShowCategory(ProvidersCategory);
        }

        _isCategoryMotionReady = true;

        if (!_hasPlayedRootEntrance)
        {
            _hasPlayedRootEntrance = true;
            _ = AppMotion.ShowAsync(
                RootGrid,
                0d,
                AppMotion.PageOffset,
                AppMotion.EmphasizedDurationMilliseconds,
                _lifetimeCancellation.Token);
        }
    }

    private void RootGrid_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (IsTeardownCommitted)
        {
            return;
        }

        ApplyNavigationLayout(e.NewSize.Width);
    }

    private async void SettingsNavigation_SelectionChanged(
        NavigationView sender,
        NavigationViewSelectionChangedEventArgs args)
    {
        if (IsCloseRequestActive ||
            _isApplyingNavigation ||
            args.SelectedItemContainer is not NavigationViewItem targetItem ||
            targetItem.Tag is not string targetCategory ||
            string.Equals(
                targetCategory,
                _currentCategory,
                StringComparison.Ordinal))
        {
            return;
        }

        int navigationIntent = ++_navigationIntentVersion;
        NavigationViewItem? previousItem = _currentNavigationItem;

        if (_isStorageBusy)
        {
            _isApplyingNavigation = true;
            SettingsNavigation.SelectedItem = previousItem;
            _isApplyingNavigation = false;
            ShowCloseGuardFeedback();
            return;
        }

        if (string.Equals(
                _currentCategory,
                ProvidersCategory,
                StringComparison.Ordinal) &&
            (ProviderSettingsView.HasUnsavedChanges ||
             ProviderSettingsView.IsMutating))
        {
            _isApplyingNavigation = true;
            SettingsNavigation.SelectedItem = previousItem;
            _isApplyingNavigation = false;

            if (ProviderSettingsView.IsMutating)
            {
                ShowCloseGuardFeedback();
                return;
            }

            bool canLeave =
                await ProviderSettingsView.RequestLeaveAsync(
                    suppressEditorMotion: true);

            if (IsCloseRequestActive ||
                navigationIntent != _navigationIntentVersion ||
                !canLeave)
            {
                return;
            }

            _isApplyingNavigation = true;
            SettingsNavigation.SelectedItem = targetItem;
            _isApplyingNavigation = false;
        }

        _currentCategory = targetCategory;
        _currentNavigationItem = targetItem;
        ShowCategory(targetCategory);
    }

    private void ShowCategory(string category)
    {
        if (IsTeardownCommitted)
        {
            return;
        }

        FrameworkElement target = category switch
        {
            ProvidersCategory => ProviderSettingsHost,
            "general" => GeneralPage,
            "appearance" => AppearancePage,
            "project-storage" => ProjectStoragePage,
            "privacy" => PrivacyPage,
            "about" => AboutPage,
            _ => ProviderSettingsHost
        };
        bool shouldAnimate =
            _isCategoryMotionReady &&
            target.Visibility != Visibility.Visible;

        _categoryMotionCancellation?.Cancel();
        _categoryMotionCancellation = null;

        AppMotion.SetVisualState(SettingsContent, 1d);

        ProviderSettingsHost.Visibility =
            category == ProvidersCategory
                ? Visibility.Visible
                : Visibility.Collapsed;
        GeneralPage.Visibility = category == "general"
            ? Visibility.Visible
            : Visibility.Collapsed;
        AppearancePage.Visibility = category == "appearance"
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProjectStoragePage.Visibility = category == "project-storage"
            ? Visibility.Visible
            : Visibility.Collapsed;
        PrivacyPage.Visibility = category == "privacy"
            ? Visibility.Visible
            : Visibility.Collapsed;
        AboutPage.Visibility = category == "about"
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (shouldAnimate)
        {
            StartCategoryEntrance(SettingsContent);
        }
    }

    private void StartCategoryEntrance(FrameworkElement target)
    {
        if (IsTeardownCommitted)
        {
            return;
        }

        CancellationTokenSource cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                _lifetimeCancellation.Token);
        _categoryMotionCancellation = cancellation;
        _ = RunCategoryEntranceAsync(target, cancellation);
    }

    private async Task RunCategoryEntranceAsync(
        FrameworkElement target,
        CancellationTokenSource cancellation)
    {
        try
        {
            await AppMotion.ShowAsync(
                target,
                0d,
                AppMotion.PageOffset,
                AppMotion.StandardDurationMilliseconds,
                cancellation.Token);
        }
        finally
        {
            if (ReferenceEquals(
                    _categoryMotionCancellation,
                    cancellation))
            {
                _categoryMotionCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void ApplyNavigationLayout(double width)
    {
        SettingsNavigation.PaneDisplayMode = width switch
        {
            >= 900 => NavigationViewPaneDisplayMode.Left,
            >= 640 => NavigationViewPaneDisplayMode.LeftCompact,
            _ => NavigationViewPaneDisplayMode.LeftMinimal
        };

        Thickness pagePadding = width < 640
            ? new Thickness(16, 22, 16, 28)
            : new Thickness(36, 32, 36, 44);
        GeneralPageContent.Padding = pagePadding;
        AppearancePageContent.Padding = pagePadding;
        ProjectStoragePageContent.Padding = pagePadding;
        PrivacyPageContent.Padding = pagePadding;
        AboutPageContent.Padding = pagePadding;
    }

    private void ResizeForDpi(double widthDip, double heightDip)
    {
        double scale = RootGrid.XamlRoot?.RasterizationScale ?? 1d;
        DisplayArea displayArea = DisplayArea.GetFromWindowId(
            AppWindow.Id,
            DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;
        int width = Math.Min(
            Math.Max(1, (int)Math.Round(widthDip * scale)),
            Math.Max(1, (int)Math.Round(workArea.Width * 0.9)));
        int height = Math.Min(
            Math.Max(1, (int)Math.Round(heightDip * scale)),
            Math.Max(1, (int)Math.Round(workArea.Height * 0.9)));

        AppWindow.MoveAndResize(
            new RectInt32(
                workArea.X + ((workArea.Width - width) / 2),
                workArea.Y + ((workArea.Height - height) / 2),
                width,
                height));
    }

    private void SettingsAppWindow_Closing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        if (IsNativeCloseCommitted)
        {
            return;
        }

        args.Cancel = true;

        if (_closeState != SettingsCloseState.Open)
        {
            return;
        }

        _ = RequestCloseFromTitleBarAsync();
    }

    private async Task RequestCloseFromTitleBarAsync()
    {
        try
        {
            _ = await RequestCloseAsync();
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AIPromptManager settings close coordination failed: {exception}");

            if (!IsTeardownCommitted)
            {
                ShowCloseGuardFeedback();
            }
        }
    }

    private void SettingsAppWindow_Destroying(
        AppWindow sender,
        object args)
    {
        _destroyingCompletion.TrySetResult(true);
    }

    private async Task ObserveNativeWindowTeardownAsync()
    {
        const int nativeTeardownPollMilliseconds = 16;

        await Task.WhenAll(
            _closedCompletion.Task,
            _destroyingCompletion.Task);

        while (WindowPresentation.IsWindowAlive(_windowHandle))
        {
            await Task.Delay(nativeTeardownPollMilliseconds);
        }

        _closeState = SettingsCloseState.NativeTeardownComplete;
    }

    private async Task<bool> WaitForNativeWindowTeardownAsync()
    {
        const int nativeTeardownTimeoutMilliseconds = 3000;

        Task completedTask = await Task.WhenAny(
            _nativeTeardownCompletion,
            Task.Delay(nativeTeardownTimeoutMilliseconds));

        if (!ReferenceEquals(completedTask, _nativeTeardownCompletion))
        {
            return false;
        }

        await _nativeTeardownCompletion;
        return true;
    }

    private void ShowCloseGuardFeedback()
    {
        CloseGuardInfoBar.Title = "暂时无法关闭设置";
        CloseGuardInfoBar.Message = _isStorageBusy
            ? "正在选择或准备新的存储位置。操作完成后即可切换分类或关闭设置。"
            : ProviderSettingsView.IsMutating
                ? "供应商配置正在保存、删除或验证。操作完成后即可切换分类或关闭设置。"
                : "设置中仍有尚未完成的操作或未保存内容，请处理后重试。";
        CloseGuardInfoBar.Severity = InfoBarSeverity.Warning;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CloseGuardInfoBar,
            $"{CloseGuardInfoBar.Title}：{CloseGuardInfoBar.Message}");
        CloseGuardInfoBar.IsOpen = true;
    }

    private void ProviderSettingsView_ProvidersChanged(
        object? sender,
        EventArgs e)
    {
        ProvidersChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool PrepareForWindowClose()
    {
        if (IsNativeCloseCommitted)
        {
            return true;
        }

        if (_closeState != SettingsCloseState.IntentPending)
        {
            return false;
        }

        _closeState = SettingsCloseState.TeardownCommitted;
        ++_navigationIntentVersion;
        bool preparationSucceeded = true;

        void RunStep(string stepName, Action step)
        {
            preparationSucceeded &=
                TryRunWindowClosePreparationStep(stepName, step);
        }

        RunStep(
            "detach root loaded handler",
            () => RootGrid.Loaded -= RootGrid_Loaded);
        RunStep(
            "detach root size handler",
            () => RootGrid.SizeChanged -= RootGrid_SizeChanged);
        RunStep(
            "detach navigation handler",
            () => SettingsNavigation.SelectionChanged -=
                SettingsNavigation_SelectionChanged);
        RunStep(
            "detach storage-location handler",
            () => ChangeProjectStorageLocationButton.Click -=
                ChangeProjectStorageLocationButton_Click);
        RunStep(
            "detach provider-change handler",
            () => ProviderSettingsView.ProvidersChanged -=
                ProviderSettingsView_ProvidersChanged);

        RunStep(
            "abandon root motion",
            () => AppMotion.AbandonForTeardown(RootGrid));
        RunStep(
            "abandon settings-content motion",
            () => AppMotion.AbandonForTeardown(SettingsContent));
        RunStep(
            "abandon provider-host motion",
            () => AppMotion.AbandonForTeardown(ProviderSettingsHost));
        RunStep(
            "abandon general-page motion",
            () => AppMotion.AbandonForTeardown(GeneralPage));
        RunStep(
            "abandon appearance-page motion",
            () => AppMotion.AbandonForTeardown(AppearancePage));
        RunStep(
            "abandon storage-page motion",
            () => AppMotion.AbandonForTeardown(ProjectStoragePage));
        RunStep(
            "abandon privacy-page motion",
            () => AppMotion.AbandonForTeardown(PrivacyPage));
        RunStep(
            "abandon about-page motion",
            () => AppMotion.AbandonForTeardown(AboutPage));
        RunStep(
            "prepare provider settings view",
            () =>
            {
                if (!ProviderSettingsView.PrepareForWindowClose())
                {
                    throw new InvalidOperationException(
                        "Provider settings view teardown did not complete.");
                }
            });
        RunStep(
            "cancel category motion",
            () =>
            {
                CancellationTokenSource? cancellation =
                    _categoryMotionCancellation;
                _categoryMotionCancellation = null;
                cancellation?.Cancel();
            });
        RunStep("cancel settings lifetime", _lifetimeCancellation.Cancel);

        if (!preparationSucceeded)
        {
            return false;
        }

        _closeState = SettingsCloseState.NativeCloseCommitted;
        return true;
    }

    private static bool TryRunWindowClosePreparationStep(
        string stepName,
        Action step)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AIPromptManager settings-window close teardown failed " +
                $"during '{stepName}': {exception}");
            return false;
        }
    }

    private void SettingsWindow_Closed(
        object sender,
        WindowEventArgs args)
    {
        Closed -= SettingsWindow_Closed;
        _closedCompletion.TrySetResult(true);
    }

    private async Task LoadApplicationStorageAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            ApplicationStorageSnapshot snapshot =
                await _applicationStorageService.GetSnapshotAsync(
                    cancellationToken);

            if (!IsTeardownCommitted)
            {
                ApplyApplicationStorageSnapshot(snapshot);
            }
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            if (IsTeardownCommitted)
            {
                return;
            }

            _hasLoadedStorageSnapshot = false;
            UpdateStorageInteractionState();
            ProjectStorageStateText.Text = "无法读取应用数据存储状态";
            ShowStorageFeedback(
                "无法读取存储状态",
                "请稍后重试。当前不会更改或迁移任何项目数据。",
                InfoBarSeverity.Error);
        }
    }

    private async void ChangeProjectStorageLocationButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsCloseRequestActive ||
            _isStorageBusy ||
            !_hasLoadedStorageSnapshot)
        {
            return;
        }

        CancellationToken cancellationToken =
            _lifetimeCancellation.Token;
        SetStorageBusy(true);

        try
        {
            FolderPicker picker = new()
            {
                SuggestedStartLocation =
                    PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List
            };
            picker.FileTypeFilter.Add("*");

            nint windowHandle =
                WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(
                picker,
                windowHandle);

            StorageFolder? selectedFolder =
                await picker.PickSingleFolderAsync();

            if (IsCloseRequestActive)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (selectedFolder is null)
            {
                return;
            }

            string selectedParentPath = selectedFolder.Path;
            if (string.IsNullOrWhiteSpace(selectedParentPath))
            {
                ShowStorageFeedback(
                    "无法使用所选文件夹",
                    "请选择本机文件系统中可写入的父目录。",
                    InfoBarSeverity.Error);
                return;
            }

            string targetPath = Path.Combine(
                selectedParentPath,
                "AIPromptManager");
            ContentDialogResult confirmation =
                await CreateStorageConfirmationDialog(
                    targetPath).ShowAsync();

            if (IsCloseRequestActive)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (confirmation != ContentDialogResult.Primary)
            {
                return;
            }

            StorageLocationResult<ApplicationStorageSnapshot> result =
                await _applicationStorageService.StageLocationChangeAsync(
                    new ChangeStorageLocationCommand(
                        selectedParentPath),
                    cancellationToken);

            if (IsCloseRequestActive)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (result.Value is not null)
            {
                ApplyApplicationStorageSnapshot(result.Value);
            }

            if (!result.IsSuccess)
            {
                ShowStorageLocationError(result.Error);
                return;
            }

            if (result.Value is null)
            {
                ShowStorageFeedback(
                    "无法确认存储位置",
                    "存储服务没有返回新的位置状态，当前目录保持不变。",
                    InfoBarSeverity.Error);
                return;
            }

            ShowStorageFeedback(
                result.Value.RestartRequired
                    ? "新位置已记录"
                    : "存储位置已更新",
                result.Value.RestartRequired
                    ? "已记录新的存储位置。应用将在下次启动时复制或继承现有项目与供应商配置，并在校验成功后切换。当前进程继续使用原位置，旧目录不会自动删除。"
                    : "应用数据位置已更新；旧目录仍会保留。",
                result.Value.RestartRequired
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Success);
            StorageLocationChanged?.Invoke(
                this,
                EventArgs.Empty);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (!IsTeardownCommitted)
            {
                ShowStorageFeedback(
                    "无法更改存储位置",
                    "选择或准备新位置时发生错误。当前目录保持不变，请稍后重试。",
                    InfoBarSeverity.Error);
            }
        }
        finally
        {
            if (!IsTeardownCommitted)
            {
                SetStorageBusy(false);
            }
        }
    }

    private ContentDialog CreateStorageConfirmationDialog(
        string targetPath)
    {
        StackPanel content = new()
        {
            Spacing = 10
        };
        content.Children.Add(new TextBlock
        {
            Text = "应用将在下次启动时把现有项目与供应商配置复制或继承到以下目录，并在切换前校验数据：",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = targetPath,
            FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(
                "Cascadia Mono, Consolas"),
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.WrapWholeWords
        });
        content.Children.Add(new TextBlock
        {
            Text = "此次确认只记录待迁移位置，不会立即复制或覆盖数据。当前进程继续使用原目录；下次启动时会复制新数据，或在识别到兼容旧数据根时直接继承，并在校验成功后切换，旧目录不会自动删除。",
            TextWrapping = TextWrapping.Wrap
        });

        return new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "在下次启动时迁移应用数据？",
            Content = content,
            PrimaryButtonText = "重启时迁移",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };
    }

    private void ApplyApplicationStorageSnapshot(
        ApplicationStorageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        string stateText = snapshot.State switch
        {
            ApplicationStorageState.Ready =>
                "本地自动保存已启用",
            ApplicationStorageState.PendingRestart =>
                "新位置已记录，等待重启",
            ApplicationStorageState.MigrationFailed =>
                "上次存储迁移未完成",
            ApplicationStorageState.Unavailable =>
                "应用数据存储不可用",
            _ => "应用数据存储状态未知"
        };
        bool locationIsUnknown =
            snapshot.State == ApplicationStorageState.Unavailable &&
            string.IsNullOrWhiteSpace(snapshot.ProjectRootPath) &&
            string.IsNullOrWhiteSpace(
                snapshot.ProviderSettingsPath);
        string locationText = locationIsUnknown
            ? "存储位置未知（未回退）"
            : snapshot.IsCustomLocation
                ? "自定义统一目录"
                : "默认分离存储";
        string activePath = locationIsUnknown
            ? "无法安全确认当前存储位置"
            : string.IsNullOrWhiteSpace(snapshot.ActiveDataRootPath) &&
              !snapshot.IsCustomLocation
                ? "尚未统一（默认分离存储）"
                : FormatStoragePath(
                    snapshot.ActiveDataRootPath,
                    "当前应用数据目录不可用");
        string projectPath = FormatStoragePath(
            snapshot.ProjectRootPath,
            "项目目录不可用");
        string providerPath = FormatStoragePath(
            snapshot.ProviderSettingsPath,
            "供应商配置文件路径不可用");
        string pendingPath = FormatStoragePath(
            snapshot.PendingDataRootPath,
            "没有待生效的位置更改");

        ProjectStorageStateText.Text = stateText;
        ProjectStorageLocationText.Text = locationText;
        ProjectStoragePathText.Text = activePath;
        ProjectStorageProjectPathText.Text = projectPath;
        ProjectStorageProviderPathText.Text = providerPath;
        ProjectStoragePendingPathText.Text = pendingPath;
        ProjectStorageNoticeText.Text =
            string.IsNullOrWhiteSpace(snapshot.Notice)
                ? "项目与工作台会自动保存。选择新父目录并确认后只记录待迁移位置；下次启动会复制或继承、校验并切换。"
                : snapshot.Notice;
        ProjectStorageNoticeText.Visibility = Visibility.Visible;

        ProjectStorageRestartRequiredPanel.Visibility =
            snapshot.RestartRequired
                ? Visibility.Visible
                : Visibility.Collapsed;
        ProjectStorageRestartRequiredText.Text =
            string.IsNullOrWhiteSpace(snapshot.PendingDataRootPath)
                ? "新位置已记录。下次启动时会复制或继承并校验数据，成功后才从新位置读取。"
                : $"已记录新位置 {snapshot.PendingDataRootPath}。下次启动时会复制或继承并校验数据，成功后才从新位置读取。";

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectStorageStateText,
            stateText);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectStorageLocationText,
            $"存储位置类型：{locationText}");
        SetPathPresentation(
            ProjectStoragePathText,
            "当前应用数据目录",
            activePath);
        SetPathPresentation(
            ProjectStorageProjectPathText,
            "项目目录",
            projectPath);
        SetPathPresentation(
            ProjectStorageProviderPathText,
            "供应商配置文件路径",
            providerPath);
        SetPathPresentation(
            ProjectStoragePendingPathText,
            "待生效应用数据目录",
            pendingPath);

        _hasLoadedStorageSnapshot = true;
        UpdateStorageInteractionState();

        ProjectStorageFeedbackInfoBar.IsOpen = false;
        if (snapshot.State == ApplicationStorageState.PendingRestart)
        {
            ShowStorageFeedback(
                "需要重启应用",
                "新位置已记录；下次启动时会复制或继承并校验，成功后切换。旧目录仍会保留。",
                InfoBarSeverity.Warning);
        }
        else if (snapshot.State ==
                 ApplicationStorageState.MigrationFailed)
        {
            ShowStorageFeedback(
                "上次迁移未完成",
                snapshot.Notice ??
                    "当前目录保持不变。请选择其他位置或稍后重试。",
                InfoBarSeverity.Error);
        }
        else if (snapshot.State ==
                 ApplicationStorageState.Unavailable)
        {
            ShowStorageFeedback(
                "应用数据存储不可用",
                snapshot.Notice ??
                    "当前无法读取或写入应用数据，请检查目录权限。",
                InfoBarSeverity.Error);
        }
    }

    private static string FormatStoragePath(
        string? path,
        string fallback)
    {
        return string.IsNullOrWhiteSpace(path)
            ? fallback
            : path;
    }

    private static void SetPathPresentation(
        TextBlock target,
        string label,
        string path)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            target,
            $"{label}：{path}");
        ToolTipService.SetToolTip(target, path);
    }

    private void SetStorageBusy(bool isBusy)
    {
        _isStorageBusy = isBusy;
        ProjectStorageBusyRing.IsActive = isBusy;
        ProjectStorageBusyRing.Visibility = isBusy
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateStorageInteractionState();
    }

    private void UpdateStorageInteractionState()
    {
        ChangeProjectStorageLocationButton.IsEnabled =
            _hasLoadedStorageSnapshot &&
            !_isStorageBusy;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ChangeProjectStorageLocationButton,
            _isStorageBusy
                ? "正在准备新的应用数据位置"
                : "更改应用数据位置");
    }

    private void ShowStorageLocationError(
        StorageLocationError? error)
    {
        string message = error?.Code switch
        {
            StorageLocationErrorCode.InvalidPath =>
                "所选位置无效。请选择本机可写入的文件夹。",
            StorageLocationErrorCode.SameLocation =>
                "所选位置与当前应用数据位置相同，未进行更改。",
            StorageLocationErrorCode.TargetConflict =>
                "目标 AIPromptManager 文件夹中存在无法安全合并的数据。请选择其他父目录。",
            StorageLocationErrorCode.TargetUnavailable =>
                "目标位置当前不可写入或不可访问，请检查权限或选择其他目录。",
            StorageLocationErrorCode.SourceUnavailable =>
                "无法读取当前应用数据，因此没有开始复制，当前目录保持不变。",
            StorageLocationErrorCode.MigrationCopyFailed =>
                "复制应用数据失败，当前目录保持不变；目标中的不完整副本不会被启用。",
            StorageLocationErrorCode.MigrationValidationFailed =>
                "新位置的数据校验失败，当前目录保持不变，请选择其他位置后重试。",
            StorageLocationErrorCode.BootstrapWriteFailed =>
                "无法安全写入或确认存储切换信息；当前目录没有切换，请稍后重试。",
            _ =>
                "存储服务未能准备新位置，当前目录保持不变。"
        };

        ShowStorageFeedback(
            "无法更改存储位置",
            message,
            InfoBarSeverity.Error);
    }

    private void ShowStorageFeedback(
        string title,
        string message,
        InfoBarSeverity severity)
    {
        ProjectStorageFeedbackInfoBar.Title = title;
        ProjectStorageFeedbackInfoBar.Message = message;
        ProjectStorageFeedbackInfoBar.Severity = severity;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectStorageFeedbackInfoBar,
            $"{title}：{message}");
        ProjectStorageFeedbackInfoBar.IsOpen = true;
    }

    private void ConfigureTitleBar()
    {
        var titleBar = AppWindow.TitleBar;
        Windows.UI.Color background =
            Windows.UI.Color.FromArgb(255, 15, 16, 18);
        Windows.UI.Color foreground =
            Windows.UI.Color.FromArgb(255, 244, 245, 246);
        Windows.UI.Color inactiveForeground =
            Windows.UI.Color.FromArgb(255, 119, 124, 134);
        Windows.UI.Color hover =
            Windows.UI.Color.FromArgb(255, 32, 34, 40);
        Windows.UI.Color pressed =
            Windows.UI.Color.FromArgb(255, 39, 42, 49);

        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = background;
        titleBar.InactiveForegroundColor = inactiveForeground;
        titleBar.ButtonBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressed;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveBackgroundColor = background;
        titleBar.ButtonInactiveForegroundColor = inactiveForeground;
    }
}

internal static class WindowPresentation
{
    private const int GwlpHwndParent = -8;
    private const int SwRestore = 9;

    public static void BindOwner(Window ownedWindow, Window ownerWindow)
    {
        ArgumentNullException.ThrowIfNull(ownedWindow);
        ArgumentNullException.ThrowIfNull(ownerWindow);

        nint ownedWindowHandle = GetWindowHandle(ownedWindow);
        nint ownerWindowHandle = GetWindowHandle(ownerWindow);

        Marshal.SetLastPInvokeError(0);
        nint previousOwner = IntPtr.Size == 8
            ? SetWindowLongPtrW(
                ownedWindowHandle,
                GwlpHwndParent,
                ownerWindowHandle)
            : new nint(
                SetWindowLongW(
                    ownedWindowHandle,
                    GwlpHwndParent,
                    ownerWindowHandle.ToInt32()));
        int errorCode = Marshal.GetLastPInvokeError();

        if (previousOwner == nint.Zero && errorCode != 0)
        {
            throw new Win32Exception(
                errorCode,
                "Failed to assign the settings window owner.");
        }
    }

    public static void ActivateAndBringToFront(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        nint windowHandle = GetWindowHandle(window);
        if (IsIconic(windowHandle))
        {
            _ = ShowWindow(windowHandle, SwRestore);
        }

        window.Activate();
        window.AppWindow.MoveInZOrderAtTop();

        // Foreground activation can be denied by Windows; owner binding still
        // keeps the settings window above its main window.
        _ = SetForegroundWindow(windowHandle);
    }

    public static void ApplyIcon(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        try
        {
            string iconPath = Path.Combine(
                AppContext.BaseDirectory,
                "Assets",
                "AIPromptManager.ico");

            if (File.Exists(iconPath))
            {
                window.AppWindow.SetIcon(iconPath);
            }
        }
        catch (Exception)
        {
            // Icon decoration must never prevent either window from opening.
        }
    }

    public static bool IsWindowAlive(nint windowHandle)
    {
        return windowHandle != nint.Zero && IsWindow(windowHandle);
    }

    private static nint GetWindowHandle(Window window)
    {
        nint windowHandle =
            WinRT.Interop.WindowNative.GetWindowHandle(window);

        if (windowHandle == nint.Zero)
        {
            throw new InvalidOperationException(
                "The WinUI window does not have a valid HWND.");
        }

        return windowHandle;
    }

    [DllImport(
        "user32.dll",
        EntryPoint = "SetWindowLongPtrW",
        ExactSpelling = true,
        SetLastError = true)]
    private static extern nint SetWindowLongPtrW(
        nint windowHandle,
        int index,
        nint newValue);

    [DllImport(
        "user32.dll",
        EntryPoint = "SetWindowLongW",
        ExactSpelling = true,
        SetLastError = true)]
    private static extern int SetWindowLongW(
        nint windowHandle,
        int index,
        int newValue);

    [DllImport(
        "user32.dll",
        EntryPoint = "IsWindow",
        ExactSpelling = true,
        SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint windowHandle);

    [DllImport(
        "user32.dll",
        EntryPoint = "IsIconic",
        ExactSpelling = true,
        SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint windowHandle);

    [DllImport(
        "user32.dll",
        EntryPoint = "ShowWindow",
        ExactSpelling = true,
        SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(
        nint windowHandle,
        int command);

    [DllImport(
        "user32.dll",
        EntryPoint = "SetForegroundWindow",
        ExactSpelling = true,
        SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(
        nint windowHandle);
}
