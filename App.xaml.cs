using System;
using AIPromptManager.Agents;
using AIPromptManager.Projects;
using AIPromptManager.Providers;
using AIPromptManager.Storage;
using AIPromptManager.Workspaces;
using Microsoft.UI.Xaml;

namespace AIPromptManager;

public partial class App : Application
{
    private ApplicationStorageService? _applicationStorageService;
    private PersistentProjectService? _projectService;
    private ProviderSettingsService? _providerSettingsService;
    private OpenAiCompatibleProjectAgent? _projectAgent;
    private InMemoryProjectWorkspaceService? _workspaceService;
    private ReferenceImageDragExportService? _referenceImageDragExportService;
    private Window? _window;

    public App()
    {
#if DEBUG
        UnhandledException += App_UnhandledException;
#endif
        InitializeComponent();
    }

    protected override async void OnLaunched(
        LaunchActivatedEventArgs args)
    {
        _applicationStorageService =
            await ApplicationStorageService.InitializeAsync();

        if (!_applicationStorageService.OwnsApplicationInstanceLease)
        {
            _applicationStorageService.Dispose();
            _applicationStorageService = null;
            Exit();
            return;
        }

        _projectService = new PersistentProjectService(
            _applicationStorageService.CreateProjectStore());
        _providerSettingsService = new ProviderSettingsService(
            _applicationStorageService.CreateProviderSettingsStore(),
            static () => DateTimeOffset.UtcNow);
        _projectAgent = new OpenAiCompatibleProjectAgent(
            _providerSettingsService);
        _workspaceService = new InMemoryProjectWorkspaceService(
            _projectAgent,
            _projectService);
        _referenceImageDragExportService =
            new ReferenceImageDragExportService(_projectService);

        ApplicationStorageSnapshot storageSnapshot =
            await _applicationStorageService.GetSnapshotAsync();

        _window = new MainWindow(
            _projectService,
            _providerSettingsService,
            _workspaceService,
            _workspaceService,
            _referenceImageDragExportService,
            _projectAgent,
            _applicationStorageService,
            storageSnapshot);
        _window.Closed += MainWindow_Closed;
        _window.Activate();
    }

    private void MainWindow_Closed(
        object sender,
        WindowEventArgs args)
    {
        if (_window is not null)
        {
            _window.Closed -= MainWindow_Closed;
            _window = null;
        }

        ReleaseApplicationServiceReferences();
    }

#if DEBUG
    private static void App_UnhandledException(
        object sender,
        Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        System.Diagnostics.Debug.WriteLine(
            $"AIPromptManager unhandled exception: {args.Exception}");
    }
#endif

    private void ReleaseApplicationServiceReferences()
    {
        // The process is exiting after the last window closes. Do not dispose
        // services underneath late continuations that are draining from the
        // WinUI dispatcher; OS process teardown releases their native handles.
        _projectAgent = null;
        _referenceImageDragExportService = null;
        _workspaceService = null;
        _providerSettingsService = null;
        _projectService = null;
        _applicationStorageService = null;
    }

}

