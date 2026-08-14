using AIPromptManager.Agents;
using AIPromptManager.Presentation;
using AIPromptManager.Projects;
using AIPromptManager.Storage;
using AIPromptManager.Providers;
using AIPromptManager.Views;
using AIPromptManager.Workspaces;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;

namespace AIPromptManager;

public sealed partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly IProjectService _projectService;
    private readonly IProviderSettingsService _providerSettingsService;
    private readonly IProjectWorkspaceService _workspaceService;
    private readonly IProjectAgentConversationService _agentConversationService;
    private readonly IReferenceImageDragExportService
        _referenceImageDragExportService;
    private readonly IProjectAgentRequestStatusSource _projectAgentRequestStatusSource;
    private readonly IApplicationStorageService _applicationStorageService;
    private ApplicationStorageSnapshot _applicationStorageSnapshot;
    private readonly Dictionary<Guid, ProjectWorkbenchView> _workbenchViews = new();
    private ProjectWorkbenchView? _scratchWorkbenchView;
    private ProjectListItemViewModel? _currentProject;
    private enum MainWindowCloseState
    {
        Open,
        IntentPending,
        TeardownCommitted,
        NativeCloseCommitted,
        Closed
    }

    private bool _isInitialized;
    private bool _hasLoadError;
    private bool _isCreateDialogOpen;
    private bool _isDeleteDialogOpen;
    private bool _hasAppliedInitialSize;
    private MainWindowCloseState _closeState;
    private SettingsWindow? _settingsWindow;
    private CancellationTokenSource? _mainSurfaceMotionCancellation;
    private bool _isMainSurfaceMotionReady;
    private long _latestProjectAgentRequestStatusVersion = -1;
    private StatusBarItemPresentation? _defaultProviderStatusPresentation =
        new(
            "正在读取模型设置",
            "正在读取模型设置",
            "正在读取本地供应商、默认模型和连接验证状态。",
            StatusBarTone.Neutral);
    private StatusBarItemPresentation? _providerStatusPresentation;
    private StatusBarItemPresentation? _requestStatusPresentation;
    private StatusBarItemPresentation? _operationStatusPresentation;

    private bool IsMainWindowClosePending =>
        _closeState == MainWindowCloseState.IntentPending;

    private bool IsWindowClosePrepared =>
        _closeState is MainWindowCloseState.TeardownCommitted or
            MainWindowCloseState.NativeCloseCommitted or
            MainWindowCloseState.Closed;

    private bool IsWindowClosing =>
        _closeState != MainWindowCloseState.Open;

    public MainWindow(
        IProjectService projectService,
        IProviderSettingsService providerSettingsService,
        IProjectWorkspaceService workspaceService,
        IProjectAgentConversationService agentConversationService,
        IReferenceImageDragExportService referenceImageDragExportService,
        IProjectAgentRequestStatusSource projectAgentRequestStatusSource,
        IApplicationStorageService applicationStorageService,
        ApplicationStorageSnapshot applicationStorageSnapshot)
    {
        ViewModel = new MainWindowViewModel(projectService);
        _projectService = projectService;
        _providerSettingsService = providerSettingsService
            ?? throw new ArgumentNullException(nameof(providerSettingsService));
        _workspaceService = workspaceService
            ?? throw new ArgumentNullException(nameof(workspaceService));
        _agentConversationService = agentConversationService
            ?? throw new ArgumentNullException(nameof(agentConversationService));
        _referenceImageDragExportService =
            referenceImageDragExportService ??
                throw new ArgumentNullException(
                    nameof(referenceImageDragExportService));
        _projectAgentRequestStatusSource = projectAgentRequestStatusSource
            ?? throw new ArgumentNullException(
                nameof(projectAgentRequestStatusSource));
        _applicationStorageService = applicationStorageService
            ?? throw new ArgumentNullException(
                nameof(applicationStorageService));
        _applicationStorageSnapshot = applicationStorageSnapshot
            ?? throw new ArgumentNullException(
                nameof(applicationStorageSnapshot));

        InitializeComponent();
        RootGrid.ActualThemeChanged += RootGrid_ActualThemeChanged;
        _projectAgentRequestStatusSource.StatusChanged +=
            ProjectAgentRequestStatusSource_StatusChanged;
        ApplyProjectAgentRequestStatus(
            _projectAgentRequestStatusSource.CurrentStatus);
        ApplyProjectStorageStatus();
        WindowPresentation.ApplyIcon(this);

        ConfigureTitleBar();

        AppWindow.Closing += MainAppWindow_Closing;
        Closed += MainWindow_Closed;
    }

    public MainWindowViewModel ViewModel { get; }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (IsWindowClosing)
        {
            return;
        }

        if (!_hasAppliedInitialSize)
        {
            _hasAppliedInitialSize = true;
            ResizeForDpi(1180, 760);
        }

        if (_isInitialized)
        {
            return;
        }

        _isInitialized = true;
        ApplyNavigationLayout(RootGrid.ActualWidth);
        ApplyResponsiveLayout(MainContentGrid.ActualWidth);
        ShowProjectCenter();
        RefreshPageState();

        try
        {
            await LoadProjectsAsync();

            if (IsWindowClosing)
            {
                return;
            }

            await RefreshProviderStatusAsync();

            if (!IsWindowClosing)
            {
                _isMainSurfaceMotionReady = true;
            }
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsWindowClosing)
        {
            return;
        }

        ApplyNavigationLayout(e.NewSize.Width);
        ApplyResponsiveLayout(MainContentGrid.ActualWidth);
    }

    private void MainContentGrid_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (IsWindowClosing)
        {
            return;
        }

        ApplyResponsiveLayout(e.NewSize.Width);
    }

    private void MainNavigationView_PaneStateChanged(
        NavigationView sender,
        object args)
    {
        if (IsWindowClosing)
        {
            return;
        }

        ApplyResponsiveLayout(MainContentGrid.ActualWidth);
    }

    private void ApplyNavigationLayout(double width)
    {
        if (width <= 0 || double.IsNaN(width) || double.IsInfinity(width))
        {
            return;
        }

        MainNavigationView.PaneDisplayMode = width switch
        {
            >= 900 => NavigationViewPaneDisplayMode.Left,
            >= 640 => NavigationViewPaneDisplayMode.LeftCompact,
            _ => NavigationViewPaneDisplayMode.LeftMinimal
        };
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0 || double.IsNaN(width) || double.IsInfinity(width))
        {
            return;
        }

        bool isWide = width >= 1000;
        bool isNarrow = width < 720;
        bool isVeryNarrow = width < 520;

        HeaderTitlePanel.Margin =
            MainNavigationView.PaneDisplayMode == NavigationViewPaneDisplayMode.LeftMinimal
                ? new Thickness(48, 0, 0, 0)
                : new Thickness(0);

        PageViewport.Padding = isWide
            ? new Thickness(40, 34, 40, 40)
            : isNarrow
                ? new Thickness(16, 22, 16, 28)
                : new Thickness(24, 28, 24, 34);

        PageTitleText.FontSize = isWide
            ? 38
            : isNarrow
                ? 30
                : 34;

        ProjectGridLayout.MinItemWidth = isNarrow
            ? 240
            : isWide
                ? 280
                : 268;

        StatusBar.Padding = isNarrow
            ? new Thickness(12, 0, 12, 0)
            : new Thickness(16, 0, 16, 0);
        ModelStatusText.MaxWidth = isNarrow
            ? 150
            : isWide
                ? 460
                : 260;
        RequestStatusText.MaxWidth = isNarrow ? 110 : 180;
        RequestStatusText.Visibility = isVeryNarrow
            ? Visibility.Collapsed
            : Visibility.Visible;
        ProjectCountStatusText.Visibility = isVeryNarrow
            ? Visibility.Collapsed
            : Visibility.Visible;
        ProjectStorageStatusText.MaxWidth = isWide ? 300 : 220;
        ProjectStorageStatusText.Visibility = isNarrow
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (isNarrow)
        {
            Grid.SetRow(HeaderTitlePanel, 0);
            Grid.SetColumn(HeaderTitlePanel, 0);
            Grid.SetColumnSpan(HeaderTitlePanel, 2);

            Grid.SetRow(NewProjectButton, 1);
            Grid.SetColumn(NewProjectButton, 0);
            Grid.SetColumnSpan(NewProjectButton, 2);
            NewProjectButton.Margin = new Thickness(0, 18, 0, 0);
            NewProjectButton.HorizontalAlignment = HorizontalAlignment.Stretch;

            Grid.SetRow(ProjectSearchTextBox, 0);
            Grid.SetColumn(ProjectSearchTextBox, 0);
            Grid.SetColumnSpan(ProjectSearchTextBox, 3);
            ProjectSearchTextBox.Margin = new Thickness(0, 0, 0, 12);

            Grid.SetRow(ProjectSortComboBox, 1);
            Grid.SetColumn(ProjectSortComboBox, 0);
            Grid.SetColumnSpan(ProjectSortComboBox, 1);
            ProjectSortComboBox.Margin = new Thickness(0);

            Grid.SetRow(ProjectCountText, 1);
            Grid.SetColumn(ProjectCountText, 1);
            Grid.SetColumnSpan(ProjectCountText, 2);
            ProjectCountText.Margin = new Thickness(16, 0, 0, 0);
        }
        else
        {
            Grid.SetRow(HeaderTitlePanel, 0);
            Grid.SetColumn(HeaderTitlePanel, 0);
            Grid.SetColumnSpan(HeaderTitlePanel, 1);

            Grid.SetRow(NewProjectButton, 0);
            Grid.SetColumn(NewProjectButton, 1);
            Grid.SetColumnSpan(NewProjectButton, 1);
            NewProjectButton.Margin = new Thickness(24, 0, 0, 0);
            NewProjectButton.HorizontalAlignment = HorizontalAlignment.Right;

            Grid.SetRow(ProjectSearchTextBox, 0);
            Grid.SetColumn(ProjectSearchTextBox, 0);
            Grid.SetColumnSpan(ProjectSearchTextBox, 1);
            ProjectSearchTextBox.Margin = new Thickness(0, 0, 12, 0);

            Grid.SetRow(ProjectSortComboBox, 0);
            Grid.SetColumn(ProjectSortComboBox, 1);
            Grid.SetColumnSpan(ProjectSortComboBox, 1);
            ProjectSortComboBox.Margin = new Thickness(0, 0, 16, 0);

            Grid.SetRow(ProjectCountText, 0);
            Grid.SetColumn(ProjectCountText, 2);
            Grid.SetColumnSpan(ProjectCountText, 1);
            ProjectCountText.Margin = new Thickness(0);
        }
    }

    private async Task LoadProjectsAsync()
    {
        if (IsWindowClosing)
        {
            return;
        }

        _hasLoadError = false;
        ActionInfoBar.IsOpen = false;

        try
        {
            Task<bool> loadTask = ViewModel.LoadProjectsAsync(
                _lifetimeCancellation.Token);
            RefreshPageState();

            bool loaded = await loadTask;

            if (IsWindowClosing)
            {
                return;
            }

            _hasLoadError = !loaded;

            if (!loaded)
            {
                ShowInfoBar(
                    ViewModel.ErrorMessage ?? "暂时无法加载项目，请重试。",
                    InfoBarSeverity.Error,
                    showRetry: true);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            if (!IsWindowClosing)
            {
                RefreshPageState();
            }
        }
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadProjectsAsync();
    }

    private void ProjectSearchTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        ViewModel.SearchQuery = ProjectSearchTextBox.Text;

        if (_isInitialized)
        {
            RefreshPageState();
        }
    }

    private void ProjectSortComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        ViewModel.SortMode =
            ProjectSortComboBox.SelectedIndex == 1
                ? ProjectSortMode.NameAscending
                : ProjectSortMode.RecentlyCreated;

        if (_isInitialized)
        {
            RefreshPageState();
        }
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.ClearSearch();

        if (ProjectSearchTextBox.Text.Length > 0)
        {
            ProjectSearchTextBox.Text = string.Empty;
        }
        else
        {
            RefreshPageState();
        }

        ProjectSearchTextBox.Focus(FocusState.Programmatic);
    }

    private async void MainNavigationView_ItemInvoked(
        NavigationView sender,
        NavigationViewItemInvokedEventArgs args)
    {
        if (IsWindowClosing)
        {
            return;
        }

        try
        {
            if (ReferenceEquals(
                    args.InvokedItemContainer,
                    ProjectCenterNavigationItem))
            {
                if (!await TryShowProjectCenterAsync() &&
                    ProjectWorkbenchHost.Visibility == Visibility.Visible)
                {
                    MainNavigationView.SelectedItem =
                        CurrentProjectNavigationItem;
                }

                return;
            }

            if (ReferenceEquals(
                    args.InvokedItemContainer,
                    CurrentProjectNavigationItem))
            {
                if (_currentProject is ProjectListItemViewModel currentProject)
                {
                    await ShowProjectWorkbenchAsync(currentProject);
                }
                else
                {
                    await ShowScratchWorkbenchAsync();
                }

                return;
            }

            if (ReferenceEquals(
                    args.InvokedItemContainer,
                    SettingsNavigationItem))
            {
                await OpenOrActivateSettingsWindowAsync();
            }
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            ShowInfoBar(
                "暂时无法切换页面，请稍后重试。",
                InfoBarSeverity.Error,
                showRetry: false);

            if (ProjectWorkbenchHost.Visibility == Visibility.Visible)
            {
                MainNavigationView.SelectedItem =
                    CurrentProjectNavigationItem;
            }
        }
    }


    private async Task OpenOrActivateSettingsWindowAsync(
        bool navigateToModelServices = false)
    {
        if (IsWindowClosing ||
            _isCreateDialogOpen ||
            _isDeleteDialogOpen)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.IsCloseInProgress)
            {
                return;
            }

            if (navigateToModelServices)
            {
                _settingsWindow.NavigateToModelServices();
            }

            _settingsWindow.ActivateAndBringToFront();
            return;
        }

        SettingsWindow settingsWindow =
            new(
                this,
                _providerSettingsService,
                _applicationStorageService);
        _settingsWindow = settingsWindow;
        settingsWindow.ProvidersChanged +=
            SettingsWindow_ProvidersChanged;
        settingsWindow.StorageLocationChanged +=
            SettingsWindow_StorageLocationChanged;
        settingsWindow.Closed += SettingsWindow_Closed;

        if (navigateToModelServices)
        {
            settingsWindow.NavigateToModelServices();
        }

        settingsWindow.ActivateAndBringToFront();

        try
        {
            await settingsWindow.LoadAsync(
                _lifetimeCancellation.Token);

            if (IsWindowClosing)
            {
                return;
            }

            await RefreshProviderStatusAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void ModelStatusButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        try
        {
            await OpenOrActivateSettingsWindowAsync(
                navigateToModelServices: true);
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            if (!IsWindowClosing)
            {
                ShowInfoBar(
                    "暂时无法打开模型服务设置，请稍后重试。",
                    InfoBarSeverity.Error,
                    showRetry: false);
            }
        }
    }

    private async void SettingsWindow_ProvidersChanged(
        object? sender,
        EventArgs e)
    {
        if (IsWindowClosing)
        {
            return;
        }

        try
        {
            await RefreshProviderStatusAsync();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void SettingsWindow_StorageLocationChanged(
        object? sender,
        EventArgs e)
    {
        if (IsWindowClosing)
        {
            return;
        }

        try
        {
            ApplicationStorageSnapshot snapshot =
                await _applicationStorageService.GetSnapshotAsync(
                    _lifetimeCancellation.Token);

            if (IsWindowClosing)
            {
                return;
            }

            _applicationStorageSnapshot = snapshot;
            ApplyProjectStorageStatus();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async void NewProjectButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsWindowClosing ||
            _isCreateDialogOpen ||
            ViewModel.IsBusy ||
            _hasLoadError ||
            RootGrid.XamlRoot is null)
        {
            return;
        }

        _isCreateDialogOpen = true;
        ActionInfoBar.IsOpen = false;
        ViewModel.ClearError();
        ProjectNameTextBox.Text = string.Empty;
        ClearProjectNameError();

        CreateProjectDialog.XamlRoot = RootGrid.XamlRoot;
        CreateProjectDialog.IsPrimaryButtonEnabled = true;

        try
        {
            await CreateProjectDialog.ShowAsync();
        }
        finally
        {
            _isCreateDialogOpen = false;
            RefreshPageState();
        }
    }

    private void CreateProjectDialog_Opened(
        ContentDialog sender,
        ContentDialogOpenedEventArgs args)
    {
        ProjectNameTextBox.Focus(FocusState.Programmatic);
    }

    private async void CreateProjectDialog_PrimaryButtonClick(
        ContentDialog sender,
        ContentDialogButtonClickEventArgs args)
    {
        ContentDialogButtonClickDeferral deferral = args.GetDeferral();
        args.Cancel = true;
        sender.IsPrimaryButtonEnabled = false;
        ClearProjectNameError();

        try
        {
            ProjectActionOutcome outcome = await ViewModel.CreateProjectAsync(
                ProjectNameTextBox.Text,
                _lifetimeCancellation.Token);

            if (outcome.IsSuccess)
            {
                if (ProjectSearchTextBox.Text.Length > 0)
                {
                    ProjectSearchTextBox.Text = string.Empty;
                }

                args.Cancel = false;
                RefreshPageState();
                return;
            }

            string message = outcome.ErrorCode switch
            {
                ProjectErrorCode.InvalidName =>
                    "请输入有效的项目名称，名称不能只包含空格或换行。",
                ProjectErrorCode.NameTooLong =>
                    $"项目名称不能超过 {ProjectRules.MaxNameLength} 个字符。",
                ProjectErrorCode.DuplicateName =>
                    "已经存在同名项目，请换一个名称。",
                _ => ViewModel.ErrorMessage ?? "暂时无法创建项目，请稍后重试。"
            };

            ShowProjectNameError(message);
        }
        catch (OperationCanceledException)
        {
            args.Cancel = true;
        }
        finally
        {
            sender.IsPrimaryButtonEnabled = true;
            deferral.Complete();
            RefreshPageState();
        }
    }

    private void ProjectNameTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        ClearProjectNameError();
    }

    private async void OpenProjectButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is Button
            {
                Tag: ProjectListItemViewModel project
            })
        {
            await ShowProjectWorkbenchAsync(project);
        }
    }

    private async void ProjectCard_DoubleTapped(
        object sender,
        DoubleTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement
            {
                Tag: ProjectListItemViewModel project
            } card ||
            e.OriginalSource is DependencyObject source &&
            IsInsideButton(source, card))
        {
            return;
        }

        e.Handled = true;
        await ShowProjectWorkbenchAsync(project);
    }

    private static bool IsInsideButton(
        DependencyObject source,
        DependencyObject boundary)
    {
        DependencyObject? current = source;

        while (current is not null &&
               !ReferenceEquals(current, boundary))
        {
            if (current is Button)
            {
                return true;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private async Task ShowProjectWorkbenchAsync(
        ProjectListItemViewModel project)
    {
        if (IsWindowClosing ||
            _isCreateDialogOpen ||
            _isDeleteDialogOpen ||
            _lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }

        if (!_workbenchViews.TryGetValue(
                project.Id,
                out ProjectWorkbenchView? workbenchView))
        {
            workbenchView = new ProjectWorkbenchView(
                this,
                _providerSettingsService,
                _workspaceService,
                _agentConversationService,
                _referenceImageDragExportService,
                new ProjectSummaryDto(project.Id, project.Name));
            workbenchView.BackRequested +=
                ProjectWorkbenchView_BackRequested;
            workbenchView.ExecutionSelectionChanged +=
                ProjectWorkbenchView_ExecutionSelectionChanged;
            workbenchView.ReferenceImageTransferStatusChanged +=
                ProjectWorkbenchView_ReferenceImageTransferStatusChanged;
            _workbenchViews.Add(project.Id, workbenchView);
        }

        bool isAlreadyVisible =
            ProjectWorkbenchHost.Visibility == Visibility.Visible &&
            ReferenceEquals(ProjectWorkbenchHost.Content, workbenchView);

        _currentProject = project;
        ProjectWorkbenchHost.Content = workbenchView;
        ProjectCenterView.Visibility = Visibility.Collapsed;
        ProjectWorkbenchHost.Visibility = Visibility.Visible;

        if (!isAlreadyVisible)
        {
            StartMainSurfaceEntrance(
                ProjectWorkbenchHost,
                AppMotion.PageOffset);
        }

        MainNavigationView.SelectedItem = CurrentProjectNavigationItem;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectCenterNavigationItem,
            "打开项目中心");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CurrentProjectNavigationItem,
            $"当前页面，{project.Name} 工作台");

        RefreshCurrentProviderStatusPresentation();
        RefreshCurrentOperationStatusPresentation();

        try
        {
            await workbenchView.LoadAsync(
                _lifetimeCancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }

        RefreshCurrentProviderStatusPresentation();
        RefreshCurrentOperationStatusPresentation();
    }

    private async Task ShowScratchWorkbenchAsync()
    {
        if (IsWindowClosing ||
            _isCreateDialogOpen ||
            _isDeleteDialogOpen ||
            _lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }

        if (_scratchWorkbenchView is null)
        {
            _scratchWorkbenchView = new ProjectWorkbenchView(
                this,
                _providerSettingsService,
                _projectService,
                _workspaceService,
                _agentConversationService,
                _referenceImageDragExportService,
                OnScratchProjectCreatedAsync);
            _scratchWorkbenchView.BackRequested +=
                ProjectWorkbenchView_BackRequested;
            _scratchWorkbenchView.ExecutionSelectionChanged +=
                ProjectWorkbenchView_ExecutionSelectionChanged;
            _scratchWorkbenchView.ReferenceImageTransferStatusChanged +=
                ProjectWorkbenchView_ReferenceImageTransferStatusChanged;
        }

        bool isAlreadyVisible =
            ProjectWorkbenchHost.Visibility == Visibility.Visible &&
            ReferenceEquals(
                ProjectWorkbenchHost.Content,
                _scratchWorkbenchView);

        ProjectWorkbenchHost.Content = _scratchWorkbenchView;
        ProjectCenterView.Visibility = Visibility.Collapsed;
        ProjectWorkbenchHost.Visibility = Visibility.Visible;

        if (!isAlreadyVisible)
        {
            StartMainSurfaceEntrance(
                ProjectWorkbenchHost,
                AppMotion.PageOffset);
        }

        MainNavigationView.SelectedItem = CurrentProjectNavigationItem;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectCenterNavigationItem,
            "打开项目中心");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CurrentProjectNavigationItem,
            "当前页面，未确认工作台草稿");

        RefreshCurrentProviderStatusPresentation();
        RefreshCurrentOperationStatusPresentation();

        try
        {
            await _scratchWorkbenchView.LoadAsync(
                _lifetimeCancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }

        RefreshCurrentProviderStatusPresentation();
        RefreshCurrentOperationStatusPresentation();
    }

    private async Task OnScratchProjectCreatedAsync(
        ProjectSummaryDto project,
        CancellationToken cancellationToken)
    {
        ProjectWorkbenchView? workbenchView = _scratchWorkbenchView;

        if (workbenchView is null)
        {
            return;
        }

        _scratchWorkbenchView = null;
        _workbenchViews.Add(project.Id, workbenchView);
        _currentProject = new ProjectListItemViewModel(project);
        ProjectWorkbenchHost.Content = workbenchView;
        ProjectCenterView.Visibility = Visibility.Collapsed;
        ProjectWorkbenchHost.Visibility = Visibility.Visible;
        MainNavigationView.SelectedItem = CurrentProjectNavigationItem;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CurrentProjectNavigationItem,
            $"当前页面，{project.Name} 工作台");
        RefreshCurrentOperationStatusPresentation();

        bool loaded;

        try
        {
            loaded = await ViewModel.LoadProjectsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            loaded = false;
        }

        _hasLoadError = !loaded;

        if (loaded)
        {
            _currentProject = ViewModel.Projects.FirstOrDefault(
                item => item.Id == project.Id) ?? _currentProject;
            ActionInfoBar.IsOpen = false;
        }
        else
        {
            ShowInfoBar(
                ViewModel.ErrorMessage ??
                    "项目已创建，但项目中心列表暂时无法刷新。",
                InfoBarSeverity.Warning,
                showRetry: true);
        }

        RefreshPageState();
    }

    private void ProjectWorkbenchView_BackRequested(
        object? sender,
        EventArgs e)
    {
        ShowProjectCenter();
    }

    private void ProjectWorkbenchView_ExecutionSelectionChanged(
        object? sender,
        EventArgs e)
    {
        if (IsWindowClosing ||
            sender is not ProjectWorkbenchView workbenchView)
        {
            return;
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            RefreshWorkbenchProviderStatusIfActive(workbenchView);
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
            RefreshWorkbenchProviderStatusIfActive(workbenchView));
    }

    private void ProjectWorkbenchView_ReferenceImageTransferStatusChanged(
        object? sender,
        EventArgs e)
    {
        if (IsWindowClosing ||
            sender is not ProjectWorkbenchView workbenchView)
        {
            return;
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            RefreshWorkbenchOperationStatusIfActive(workbenchView);
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
            RefreshWorkbenchOperationStatusIfActive(workbenchView));
    }

    private void RefreshWorkbenchProviderStatusIfActive(
        ProjectWorkbenchView workbenchView)
    {
        if (!IsWindowClosing &&
            ProjectWorkbenchHost.Visibility == Visibility.Visible &&
            ReferenceEquals(
                ProjectWorkbenchHost.Content,
                workbenchView))
        {
            RefreshCurrentProviderStatusPresentation();
        }
    }

    private void RefreshWorkbenchOperationStatusIfActive(
        ProjectWorkbenchView workbenchView)
    {
        if (!IsWindowClosing &&
            ProjectWorkbenchHost.Visibility == Visibility.Visible &&
            ReferenceEquals(
                ProjectWorkbenchHost.Content,
                workbenchView))
        {
            RefreshCurrentOperationStatusPresentation();
        }
    }

    private async Task<bool> TryShowProjectCenterAsync()
    {
        if (ProjectWorkbenchHost.Visibility != Visibility.Visible ||
            ProjectWorkbenchHost.Content is not ProjectWorkbenchView workbenchView)
        {
            ShowProjectCenter();
            return true;
        }

        ProjectWorkbenchLifecycleTransitionResult result =
            await workbenchView.TryPrepareLifecycleTransitionAsync(
                _lifetimeCancellation.Token);

        if (result != ProjectWorkbenchLifecycleTransitionResult.Acquired)
        {
            ShowWorkbenchTransitionFailure(
                workbenchView,
                result,
                "返回项目中心");
            return false;
        }

        try
        {
            ShowProjectCenter();
            return true;
        }
        finally
        {
            workbenchView.EndLifecycleTransition();
        }
    }

    private async Task<List<ProjectWorkbenchView>?>
        TryPrepareAllWorkbenchLifecycleTransitionsAsync()
    {
        List<ProjectWorkbenchView> prepared = new();
        List<ProjectWorkbenchView> workbenches =
            new(_workbenchViews.Values);

        if (_scratchWorkbenchView is ProjectWorkbenchView scratchWorkbench &&
            !workbenches.Contains(scratchWorkbench))
        {
            workbenches.Add(scratchWorkbench);
        }

        try
        {
            foreach (ProjectWorkbenchView workbenchView in workbenches)
            {
                ProjectWorkbenchLifecycleTransitionResult result =
                    await workbenchView.TryPrepareLifecycleTransitionAsync(
                        _lifetimeCancellation.Token);

                if (result ==
                    ProjectWorkbenchLifecycleTransitionResult.Acquired)
                {
                    prepared.Add(workbenchView);
                    continue;
                }

                for (int index = prepared.Count - 1;
                     index >= 0;
                     index--)
                {
                    prepared[index].EndLifecycleTransition();
                }

                ShowWorkbenchTransitionFailure(
                    workbenchView,
                    result,
                    "关闭应用");
                return null;
            }

            return prepared;
        }
        catch
        {
            for (int index = prepared.Count - 1; index >= 0; index--)
            {
                prepared[index].EndLifecycleTransition();
            }

            throw;
        }
    }

    private void ShowWorkbenchTransitionFailure(
        ProjectWorkbenchView workbenchView,
        ProjectWorkbenchLifecycleTransitionResult result,
        string actionName)
    {
        string message = result switch
        {
            ProjectWorkbenchLifecycleTransitionResult.AgentOperationInProgress =>
                "当前 Agent 操作正在进行，请完成后重试。",
            ProjectWorkbenchLifecycleTransitionResult.TransitionAlreadyPending =>
                "当前项目正在保存，请稍后重试。",
            ProjectWorkbenchLifecycleTransitionResult.SaveFailed =>
                workbenchView.ViewModel.SaveErrorMessage ??
                    $"项目“{workbenchView.ViewModel.ProjectName}”未能自动保存，无法{actionName}。请返回该项目检查保存错误后重试。",
            _ => $"暂时无法{actionName}，请稍后重试。"
        };
        InfoBarSeverity severity =
            result == ProjectWorkbenchLifecycleTransitionResult.SaveFailed
                ? InfoBarSeverity.Error
                : InfoBarSeverity.Warning;

        ShowInfoBar(message, severity, showRetry: false);
    }

    private async Task RemoveProjectWorkbenchAsync(
        Guid projectId,
        CancellationToken cancellationToken)
    {
        if (_workbenchViews.TryGetValue(
                projectId,
                out ProjectWorkbenchView? workbenchView))
        {
            await workbenchView.StopAutosaveAndWaitAsync(
                cancellationToken);
            _workbenchViews.Remove(projectId);
            workbenchView.BackRequested -=
                ProjectWorkbenchView_BackRequested;
            workbenchView.ExecutionSelectionChanged -=
                ProjectWorkbenchView_ExecutionSelectionChanged;
            workbenchView.ReferenceImageTransferStatusChanged -=
                ProjectWorkbenchView_ReferenceImageTransferStatusChanged;
            workbenchView.Dispose();

            if (ReferenceEquals(
                    ProjectWorkbenchHost.Content,
                    workbenchView))
            {
                ProjectWorkbenchHost.Content = null;
            }
        }

        if (_currentProject?.Id == projectId)
        {
            _currentProject = null;
            ShowProjectCenter();
        }

        await _workspaceService.RemoveWorkspaceAsync(
            projectId,
            cancellationToken);
    }

    private async void DeleteProjectButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsWindowClosing ||
            _isDeleteDialogOpen ||
            RootGrid.XamlRoot is null ||
            sender is not Button button ||
            button.Tag is not ProjectListItemViewModel project)
        {
            return;
        }

        _isDeleteDialogOpen = true;
        ProjectWorkbenchView? preparedWorkbench = null;
        bool transitionHeld = false;

        try
        {
            DeleteProjectDialog.XamlRoot = RootGrid.XamlRoot;
            DeleteProjectDialog.Title = $"删除“{project.Name}”？";

            ContentDialogResult confirmation =
                await DeleteProjectDialog.ShowAsync();

            if (confirmation != ContentDialogResult.Primary ||
                IsMainWindowClosePending)
            {
                return;
            }

            button.IsEnabled = false;

            if (_workbenchViews.TryGetValue(
                    project.Id,
                    out preparedWorkbench))
            {
                ProjectWorkbenchLifecycleTransitionResult result =
                    await preparedWorkbench
                        .TryPrepareLifecycleTransitionAsync(
                            _lifetimeCancellation.Token);

                if (result !=
                    ProjectWorkbenchLifecycleTransitionResult.Acquired)
                {
                    ShowWorkbenchTransitionFailure(
                        preparedWorkbench,
                        result,
                        "删除项目");
                    return;
                }

                transitionHeld = true;
            }

            ProjectActionOutcome outcome = await ViewModel.DeleteProjectAsync(
                project.Id,
                _lifetimeCancellation.Token);

            if (!outcome.IsSuccess)
            {
                InfoBarSeverity severity =
                    outcome.ErrorCode == ProjectErrorCode.NotFound
                        ? InfoBarSeverity.Warning
                        : InfoBarSeverity.Error;

                if (outcome.ErrorCode == ProjectErrorCode.NotFound)
                {
                    await RemoveProjectWorkbenchAsync(
                        project.Id,
                        _lifetimeCancellation.Token);
                    transitionHeld = false;
                }

                ShowInfoBar(
                    ViewModel.ErrorMessage ?? "暂时无法删除项目，请稍后重试。",
                    severity,
                    showRetry: false);
                return;
            }

            await RemoveProjectWorkbenchAsync(
                project.Id,
                _lifetimeCancellation.Token);
            transitionHeld = false;
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch
        {
            ShowInfoBar(
                "删除项目时发生意外错误，项目未删除。请稍后重试。",
                InfoBarSeverity.Error,
                showRetry: false);
        }
        finally
        {
            if (transitionHeld && preparedWorkbench is not null)
            {
                preparedWorkbench.EndLifecycleTransition();
            }

            button.IsEnabled = true;
            _isDeleteDialogOpen = false;
            RefreshPageState();
        }
    }

    private void ShowProjectCenter()
    {
        bool isAlreadyVisible =
            ProjectCenterView.Visibility == Visibility.Visible;

        ProjectWorkbenchHost.Visibility = Visibility.Collapsed;
        ProjectCenterView.Visibility = Visibility.Visible;

        if (!isAlreadyVisible)
        {
            StartMainSurfaceEntrance(
                ProjectCenterView,
                -AppMotion.PageOffset);
        }

        MainNavigationView.SelectedItem = ProjectCenterNavigationItem;

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectCenterNavigationItem,
            "当前页面，项目中心");

        string workbenchNavigationName = _currentProject is
            ProjectListItemViewModel currentProject
                ? $"打开 {currentProject.Name} 工作台"
                : _scratchWorkbenchView is not null
                    ? "打开未确认工作台草稿"
                    : "打开工作台";

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            CurrentProjectNavigationItem,
            workbenchNavigationName);

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            SettingsNavigationItem,
            "打开设置");

        RefreshCurrentProviderStatusPresentation();
        RefreshCurrentOperationStatusPresentation();
    }

    private void StartMainSurfaceEntrance(
        FrameworkElement target,
        double fromTranslateX)
    {
        _mainSurfaceMotionCancellation?.Cancel();
        _mainSurfaceMotionCancellation = null;

        AppMotion.SetVisualState(ProjectCenterView, 1d);
        AppMotion.SetVisualState(ProjectWorkbenchHost, 1d);

        if (!_isMainSurfaceMotionReady ||
            _lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }

        CancellationTokenSource cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                _lifetimeCancellation.Token);
        _mainSurfaceMotionCancellation = cancellation;
        _ = RunMainSurfaceEntranceAsync(
            target,
            fromTranslateX,
            cancellation);
    }

    private async Task RunMainSurfaceEntranceAsync(
        FrameworkElement target,
        double fromTranslateX,
        CancellationTokenSource cancellation)
    {
        try
        {
            await AppMotion.ShowAsync(
                target,
                fromTranslateX,
                0d,
                AppMotion.StandardDurationMilliseconds,
                cancellation.Token);
        }
        finally
        {
            if (ReferenceEquals(
                    _mainSurfaceMotionCancellation,
                    cancellation))
            {
                _mainSurfaceMotionCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void ProjectAgentRequestStatusSource_StatusChanged(
        object? sender,
        ProjectAgentRequestStatusChangedEventArgs e)
    {
        if (IsWindowClosing)
        {
            return;
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyProjectAgentRequestStatus(e.Status);
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsWindowClosing)
            {
                ApplyProjectAgentRequestStatus(e.Status);
            }
        });
    }

    private void ApplyProjectAgentRequestStatus(
        ProjectAgentRequestStatus status)
    {
        if (IsWindowClosing ||
            status.Version <= _latestProjectAgentRequestStatusVersion)
        {
            return;
        }

        _latestProjectAgentRequestStatusVersion = status.Version;
        _requestStatusPresentation =
            MainStatusBarPresentation.CreateRequestStatus(status);
        ApplyRequestStatusPresentation(_requestStatusPresentation);
    }

    private void ApplyRequestStatusPresentation(
        StatusBarItemPresentation presentation)
    {
        Brush dotBrush = ResolveStatusBrush(presentation.Tone);
        Brush textBrush = ResolveStatusBrush(
            presentation.Tone,
            forText: true);

        RequestStatusText.Text = presentation.Text;
        RequestStatusText.Foreground = textBrush;
        RequestStatusDot.Fill = dotBrush;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            RequestStatusPanel,
            presentation.AutomationName);
        ToolTipService.SetToolTip(
            RequestStatusPanel,
            presentation.ToolTip);
    }

    private void RefreshCurrentOperationStatusPresentation()
    {
        StatusBarItemPresentation? presentation = null;

        if (!IsWindowClosing &&
            !_lifetimeCancellation.IsCancellationRequested &&
            ProjectWorkbenchHost.Visibility == Visibility.Visible &&
            ProjectWorkbenchHost.Content is
                ProjectWorkbenchView workbenchView)
        {
            presentation =
                MainStatusBarPresentation.CreateReferenceImageTransferNotice(
                    workbenchView.ViewModel.ImageTransferState,
                    workbenchView.ViewModel.ReferenceImageTransferStatusText,
                    workbenchView.ViewModel.HasError);
        }

        ApplyOperationStatusPresentation(presentation);
    }

    private void ApplyOperationStatusPresentation(
        StatusBarItemPresentation? presentation)
    {
        _operationStatusPresentation = presentation;

        if (presentation is null)
        {
            OperationStatusText.Text = string.Empty;
            OperationStatusPanel.Visibility = Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                OperationStatusPanel,
                "没有应用提示");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
                OperationStatusPanel,
                Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Off);
            ToolTipService.SetToolTip(OperationStatusPanel, null);
            return;
        }

        Brush dotBrush = ResolveStatusBrush(presentation.Tone);
        Brush textBrush = ResolveStatusBrush(
            presentation.Tone,
            forText: true);

        OperationStatusText.Text = presentation.Text;
        OperationStatusText.Foreground = textBrush;
        OperationStatusDot.Fill = dotBrush;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            OperationStatusPanel,
            presentation.AutomationName);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
            OperationStatusPanel,
            presentation.Tone == StatusBarTone.Error
                ? Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive
                : Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        ToolTipService.SetToolTip(
            OperationStatusPanel,
            presentation.ToolTip);
        OperationStatusPanel.Visibility = Visibility.Visible;
    }

    private async Task RefreshProviderStatusAsync()
    {
        if (IsWindowClosing)
        {
            return;
        }

        ProviderResult<ProviderSettingsSnapshotDto> result =
            await _providerSettingsService.GetSnapshotAsync(
                _lifetimeCancellation.Token);

        if (IsWindowClosing)
        {
            return;
        }

        _defaultProviderStatusPresentation =
            MainStatusBarPresentation.CreateProviderStatus(result);

        if (result.IsSuccess && result.Value is not null)
        {
            RefreshWorkbenchExecutionVerificationMetadata(result.Value);
        }

        RefreshCurrentProviderStatusPresentation();
    }

    private void RefreshWorkbenchExecutionVerificationMetadata(
        ProviderSettingsSnapshotDto snapshot)
    {
        HashSet<ProjectWorkbenchView> refreshed = new();

        foreach (ProjectWorkbenchView workbenchView in
                 _workbenchViews.Values)
        {
            if (refreshed.Add(workbenchView))
            {
                workbenchView.RefreshExecutionVerificationMetadata(snapshot);
            }
        }

        if (_scratchWorkbenchView is ProjectWorkbenchView scratchWorkbench &&
            refreshed.Add(scratchWorkbench))
        {
            scratchWorkbench.RefreshExecutionVerificationMetadata(snapshot);
        }
    }

    private void RefreshCurrentProviderStatusPresentation()
    {
        if (IsWindowClosing ||
            _lifetimeCancellation.IsCancellationRequested)
        {
            return;
        }

        StatusBarItemPresentation? presentation =
            _defaultProviderStatusPresentation;

        if (ProjectWorkbenchHost.Visibility == Visibility.Visible &&
            ProjectWorkbenchHost.Content is
                ProjectWorkbenchView workbenchView)
        {
            if (workbenchView.CurrentExecutionStatus is
                WorkbenchExecutionStatus status)
            {
                presentation =
                    MainStatusBarPresentation
                        .CreateWorkbenchProviderStatus(status);
            }
            else if (workbenchView.ViewModel
                         .IsExecutionSelectionInitialized)
            {
                presentation = new StatusBarItemPresentation(
                    "当前工作台未选择模型",
                    "当前工作台未选择执行模型",
                    "请从工作台顶栏选择供应商模型后再发送模型请求。" +
                    Environment.NewLine +
                    "此选择仅作用于当前工作台会话。",
                    StatusBarTone.Warning);
            }
        }

        if (presentation is null)
        {
            return;
        }

        _providerStatusPresentation = presentation;
        ApplyProviderStatusPresentation(presentation);
    }

    private void ApplyProviderStatusPresentation(
        StatusBarItemPresentation presentation)
    {
        Brush dotBrush = ResolveStatusBrush(presentation.Tone);
        Brush textBrush = ResolveStatusBrush(
            presentation.Tone,
            forText: true);

        ModelStatusText.Text = presentation.Text;
        ModelStatusText.Foreground = textBrush;
        ModelStatusDot.Fill = dotBrush;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ModelStatusButton,
            presentation.AutomationName);
        ToolTipService.SetToolTip(
            ModelStatusButton,
            presentation.ToolTip);
    }

    private void RootGrid_ActualThemeChanged(
        FrameworkElement sender,
        object args)
    {
        if (IsWindowClosing)
        {
            return;
        }

        if (_providerStatusPresentation is not null)
        {
            ApplyProviderStatusPresentation(_providerStatusPresentation);
        }

        if (_requestStatusPresentation is not null)
        {
            ApplyRequestStatusPresentation(_requestStatusPresentation);
        }

        if (_operationStatusPresentation is not null)
        {
            ApplyOperationStatusPresentation(_operationStatusPresentation);
        }

        ApplyProjectStorageStatus();
    }

    private static Brush ResolveStatusBrush(
        StatusBarTone tone,
        bool forText = false)
    {
        string resourceKey = tone switch
        {
            StatusBarTone.Accent => "AppSelectionStrokeBrush",
            StatusBarTone.Success => "SuccessBrush",
            StatusBarTone.Warning => "WarningBrush",
            StatusBarTone.Error => "DangerBrush",
            _ when forText => "SecondaryBrush",
            _ => "TertiaryBrush"
        };

        return Application.Current.Resources[resourceKey] as Brush
            ?? throw new InvalidOperationException(
                $"缺少状态栏画刷资源：{resourceKey}");
    }

    private void RefreshPageState()
    {
        bool isLoading = ViewModel.IsLoading;
        bool canUseProjectControls = !isLoading && !_hasLoadError;
        bool showProjects =
            canUseProjectControls &&
            ViewModel.HasVisibleProjects;
        bool showEmpty =
            canUseProjectControls &&
            !ViewModel.HasProjects;
        bool showFilteredEmpty =
            canUseProjectControls &&
            ViewModel.HasNoSearchResults;

        LoadingPanel.Visibility = isLoading
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProjectsListView.Visibility = showProjects
            ? Visibility.Visible
            : Visibility.Collapsed;
        EmptyState.Visibility = showEmpty
            ? Visibility.Visible
            : Visibility.Collapsed;
        FilteredEmptyState.Visibility = showFilteredEmpty
            ? Visibility.Visible
            : Visibility.Collapsed;

        ProjectCountText.Text = ViewModel.ProjectCountText;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectCountText,
            $"项目数量，{ViewModel.ProjectCountText}");

        string statusBarProjectCount = ViewModel.StatusBarProjectCountText;
        ProjectCountStatusText.Text = statusBarProjectCount;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectCountStatusPanel,
            $"项目数量，{statusBarProjectCount}");
        ToolTipService.SetToolTip(
            ProjectCountStatusPanel,
            statusBarProjectCount);

        NewProjectButton.IsEnabled =
            canUseProjectControls &&
            !ViewModel.IsCreating;
        ProjectSearchTextBox.IsEnabled = canUseProjectControls;
        ProjectSortComboBox.IsEnabled = canUseProjectControls;
        ClearSearchButton.IsEnabled = canUseProjectControls;
        RetryButton.IsEnabled = !isLoading;
    }

    private void ShowInfoBar(
        string message,
        InfoBarSeverity severity,
        bool showRetry)
    {
        ActionInfoBar.Message = message;
        ActionInfoBar.Severity = severity;
        ActionInfoBar.Title = severity == InfoBarSeverity.Warning
            ? "项目状态已更新"
            : "操作未完成";
        RetryButton.Visibility = showRetry
            ? Visibility.Visible
            : Visibility.Collapsed;
        ActionInfoBar.IsClosable = !showRetry;
        ActionInfoBar.IsOpen = true;
    }

    private void ShowProjectNameError(string message)
    {
        ProjectNameErrorText.Text = message;
        ProjectNameErrorText.Visibility = Visibility.Visible;
        ProjectNameTextBox.Focus(FocusState.Programmatic);
        ProjectNameTextBox.SelectAll();
    }

    private void SettingsWindow_Closed(
        object sender,
        WindowEventArgs args)
    {
        if (sender is not SettingsWindow settingsWindow ||
            !ReferenceEquals(_settingsWindow, settingsWindow))
        {
            return;
        }

        settingsWindow.ProvidersChanged -=
            SettingsWindow_ProvidersChanged;
        settingsWindow.StorageLocationChanged -=
            SettingsWindow_StorageLocationChanged;
        settingsWindow.Closed -= SettingsWindow_Closed;
        _ = ReleaseSettingsWindowReferenceAfterNativeTeardownAsync(
            settingsWindow);
    }

    private async Task ReleaseSettingsWindowReferenceAfterNativeTeardownAsync(
        SettingsWindow settingsWindow)
    {
        try
        {
            await settingsWindow.NativeTeardownCompletion;

            if (ReferenceEquals(_settingsWindow, settingsWindow))
            {
                _settingsWindow = null;
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AIPromptManager settings native teardown failed: {exception}");
        }
    }

    private void MainAppWindow_Closing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        if (_closeState is MainWindowCloseState.NativeCloseCommitted or
                MainWindowCloseState.Closed)
        {
            return;
        }

        args.Cancel = true;

        if (_closeState != MainWindowCloseState.Open)
        {
            return;
        }

        _ = CloseMainWindowAfterSettingsAsync();
    }

    private async Task CloseMainWindowAfterSettingsAsync()
    {
        if (_closeState != MainWindowCloseState.Open)
        {
            return;
        }

        _closeState = MainWindowCloseState.IntentPending;
        List<ProjectWorkbenchView>? preparedWorkbenches = null;

        try
        {
            await Task.Yield();

            if (_closeState != MainWindowCloseState.IntentPending)
            {
                return;
            }

            if (_isCreateDialogOpen || _isDeleteDialogOpen)
            {
                ShowInfoBar(
                    "当前项目操作尚未完成，请完成后重试。",
                    InfoBarSeverity.Warning,
                    showRetry: false);
                return;
            }

            SettingsWindow? settingsWindow = _settingsWindow;

            preparedWorkbenches =
                await TryPrepareAllWorkbenchLifecycleTransitionsAsync();

            if (preparedWorkbenches is null)
            {
                return;
            }

            if (settingsWindow is not null &&
                !await settingsWindow.RequestCloseAsync())
            {
                return;
            }

            if (!PrepareForWindowClose())
            {
                return;
            }

            Close();
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AIPromptManager close coordination failed: {exception}");

            if (_closeState == MainWindowCloseState.IntentPending)
            {
                ShowInfoBar(
                    "保存项目草稿时发生意外错误，应用未关闭。请稍后重试。",
                    InfoBarSeverity.Error,
                    showRetry: false);
            }
        }
        finally
        {
            if (_closeState == MainWindowCloseState.IntentPending &&
                preparedWorkbenches is not null)
            {
                for (int index = preparedWorkbenches.Count - 1;
                     index >= 0;
                     index--)
                {
                    preparedWorkbenches[index]
                        .EndLifecycleTransition();
                }
            }

            if (_closeState == MainWindowCloseState.IntentPending)
            {
                _closeState = MainWindowCloseState.Open;
            }
        }
    }

    private bool PrepareForWindowClose()
    {
        if (_closeState is MainWindowCloseState.NativeCloseCommitted or
                MainWindowCloseState.Closed)
        {
            return true;
        }

        if (_closeState != MainWindowCloseState.IntentPending)
        {
            return false;
        }

        _closeState = MainWindowCloseState.TeardownCommitted;
        bool succeeded = true;

        succeeded &= TryRunCloseTeardownStep(
            () => _projectAgentRequestStatusSource.StatusChanged -=
                ProjectAgentRequestStatusSource_StatusChanged,
            "detach project agent status handler");
        succeeded &= TryRunCloseTeardownStep(
            () => RootGrid.ActualThemeChanged -= RootGrid_ActualThemeChanged,
            "detach main theme handler");
        succeeded &= TryRunCloseTeardownStep(
            () => AppMotion.AbandonForTeardown(ProjectCenterView),
            "abandon project center motion");
        succeeded &= TryRunCloseTeardownStep(
            () => AppMotion.AbandonForTeardown(ProjectWorkbenchHost),
            "abandon workbench host motion");
        succeeded &= TryRunCloseTeardownStep(
            () =>
            {
                try
                {
                    _mainSurfaceMotionCancellation?.Cancel();
                }
                finally
                {
                    _mainSurfaceMotionCancellation = null;
                }
            },
            "cancel main surface motion");

        foreach (ProjectWorkbenchView workbenchView in
                 _workbenchViews.Values)
        {
            succeeded &= TryRunCloseTeardownStep(
                () =>
                {
                    workbenchView.BackRequested -=
                        ProjectWorkbenchView_BackRequested;
                    workbenchView.ExecutionSelectionChanged -=
                        ProjectWorkbenchView_ExecutionSelectionChanged;
                    workbenchView.ReferenceImageTransferStatusChanged -=
                        ProjectWorkbenchView_ReferenceImageTransferStatusChanged;
                },
                "detach project workbench handlers");
            succeeded &= TryRunCloseTeardownStep(
                workbenchView.PrepareForOwnerWindowClose,
                "prepare project workbench for owner close");
        }

        if (_scratchWorkbenchView is ProjectWorkbenchView scratchWorkbench)
        {
            succeeded &= TryRunCloseTeardownStep(
                () =>
                {
                    scratchWorkbench.BackRequested -=
                        ProjectWorkbenchView_BackRequested;
                    scratchWorkbench.ExecutionSelectionChanged -=
                        ProjectWorkbenchView_ExecutionSelectionChanged;
                    scratchWorkbench.ReferenceImageTransferStatusChanged -=
                        ProjectWorkbenchView_ReferenceImageTransferStatusChanged;
                },
                "detach scratch workbench handlers");
            succeeded &= TryRunCloseTeardownStep(
                scratchWorkbench.PrepareForOwnerWindowClose,
                "prepare scratch workbench for owner close");
        }

        // Keep the live workbench visual tree attached until Window.Close()
        // completes. Pre-close Dispose()/Content=null synchronously triggers
        // XAML unload, timer, dialog and animation teardown while the native
        // window is already closing.
        succeeded &= TryRunCloseTeardownStep(
            _lifetimeCancellation.Cancel,
            "cancel main window lifetime");

        if (!succeeded)
        {
            return false;
        }

        _closeState = MainWindowCloseState.NativeCloseCommitted;
        return true;
    }

    private static bool TryRunCloseTeardownStep(
        Action action,
        string operation)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(
                $"AIPromptManager main window teardown step failed " +
                $"({operation}): {exception}");
            return false;
        }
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

    private void ClearProjectNameError()
    {
        ProjectNameErrorText.Text = string.Empty;
        ProjectNameErrorText.Visibility = Visibility.Collapsed;
    }

    private void ApplyProjectStorageStatus()
    {
        string status = _applicationStorageSnapshot.State switch
        {
            ApplicationStorageState.Ready
                when _applicationStorageSnapshot.IsCustomLocation =>
                "项目与供应商配置保存到自定义位置",
            ApplicationStorageState.Ready =>
                "项目与供应商配置自动保存到本机",
            ApplicationStorageState.PendingRestart =>
                "新存储位置将在重启后迁移并生效",
            ApplicationStorageState.MigrationFailed =>
                "存储迁移未完成，仍使用原位置",
            ApplicationStorageState.Unavailable =>
                "应用数据存储不可用",
            _ => "应用数据存储状态未知"
        };
        StatusBarTone tone = _applicationStorageSnapshot.State switch
        {
            ApplicationStorageState.PendingRestart => StatusBarTone.Warning,
            ApplicationStorageState.MigrationFailed => StatusBarTone.Error,
            ApplicationStorageState.Unavailable => StatusBarTone.Error,
            ApplicationStorageState.Ready => StatusBarTone.Neutral,
            _ => StatusBarTone.Warning
        };
        Brush iconBrush = ResolveStatusBrush(tone);
        Brush textBrush = ResolveStatusBrush(tone, forText: true);

        List<string> tooltipLines = [status];

        if (!string.IsNullOrWhiteSpace(
                _applicationStorageSnapshot.ProjectRootPath))
        {
            tooltipLines.Add(
                $"项目：{_applicationStorageSnapshot.ProjectRootPath}");
        }

        if (!string.IsNullOrWhiteSpace(
                _applicationStorageSnapshot.ProviderSettingsPath))
        {
            tooltipLines.Add(
                $"供应商配置：{_applicationStorageSnapshot.ProviderSettingsPath}");
        }

        if (!string.IsNullOrWhiteSpace(
                _applicationStorageSnapshot.PendingDataRootPath))
        {
            tooltipLines.Add(
                $"待生效：{_applicationStorageSnapshot.PendingDataRootPath}");
        }

        if (!string.IsNullOrWhiteSpace(
                _applicationStorageSnapshot.Notice))
        {
            tooltipLines.Add(_applicationStorageSnapshot.Notice);
        }

        ProjectStorageStatusText.Text = status;
        ProjectStorageStatusText.Foreground = textBrush;
        ProjectStorageStatusIcon.Foreground = iconBrush;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
            ProjectStorageStatusPanel,
            $"数据存储，{status}");
        ToolTipService.SetToolTip(
            ProjectStorageStatusPanel,
            string.Join(Environment.NewLine, tooltipLines));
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
        Windows.UI.Color buttonHoverBackground =
            Windows.UI.Color.FromArgb(255, 32, 34, 40);
        Windows.UI.Color buttonPressedBackground =
            Windows.UI.Color.FromArgb(255, 39, 42, 49);

        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = background;
        titleBar.InactiveForegroundColor = inactiveForeground;
        titleBar.ButtonBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = buttonHoverBackground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = buttonPressedBackground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveBackgroundColor = background;
        titleBar.ButtonInactiveForegroundColor = inactiveForeground;
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _closeState = MainWindowCloseState.Closed;
        Closed -= MainWindow_Closed;

        // Late async continuations may still observe this token while WinUI is
        // releasing the native tree. Cancellation happens before Close(); the
        // process owns the CTS until exit so teardown never races Dispose().
    }
}
