using AIPromptManager.Presentation;
using AIPromptManager.Providers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Views;

public sealed partial class SettingsView : UserControl
{
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private bool _isSynchronizingControls;
    private bool _isClearingPassword;
    private bool _isDeleteDialogOpen;
    private bool _isVerificationDialogOpen;
    private bool _hasCompletedInitialLoad;
    private bool? _lastEditorOpen;
    private bool _suppressNextEditorMotion;
    private int _editorIntentVersion;
    private long _editorMotionVersion;
    private CancellationTokenSource? _editorMotionCancellation;
    private const double ContentMaxWidth = 960;
    private const double ExtraWideProviderPaneMinHeight = 320;
    private const double ExtraWideProviderPaneMaxHeight = 560;

    private Task<bool>? _pendingLeaveRequest;
    private bool _isExtraWideLayout;
    private bool _isCloseRequestPending;
    private bool _isWindowClosePrepared;
    private bool _windowClosePreparationSucceeded;

    private bool IsInteractionBlocked =>
        _isWindowClosePrepared || _isCloseRequestPending;

    public SettingsView(IProviderSettingsService providerSettingsService)
    {
        ViewModel = new SettingsViewModel(
            providerSettingsService
            ?? throw new ArgumentNullException(
                nameof(providerSettingsService)));

        InitializeComponent();
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        UpdateVisualState();
        _lastEditorOpen = ViewModel.IsEditorOpen;
    }

    public event EventHandler? ProvidersChanged;

    public SettingsViewModel ViewModel { get; }

    public bool HasUnsavedChanges => ViewModel.HasUnsavedChanges;

    public bool IsMutating => ViewModel.IsMutating;

    internal bool HasBlockingInteraction =>
        ViewModel.IsMutating ||
        _isDeleteDialogOpen ||
        _isVerificationDialogOpen ||
        _pendingLeaveRequest is not null;

    internal void BeginCloseRequest()
    {
        if (_isWindowClosePrepared || _isCloseRequestPending)
        {
            return;
        }

        _isCloseRequestPending = true;
        ++_editorIntentVersion;
        PageScrollViewer.IsEnabled = false;
    }

    internal void EndCloseRequest()
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        _isCloseRequestPending = false;
        PageScrollViewer.IsEnabled = true;
    }

    internal bool PrepareForWindowClose()
    {
        if (_isWindowClosePrepared)
        {
            return _windowClosePreparationSucceeded;
        }

        _isWindowClosePrepared = true;
        _isCloseRequestPending = true;
        ++_editorIntentVersion;
        bool preparationSucceeded = true;

        void RunStep(string stepName, Action step)
        {
            preparationSucceeded &=
                TryRunWindowClosePreparationStep(stepName, step);
        }

        RunStep(
            "detach page size handler",
            () => PageScrollViewer.SizeChanged -= PageScrollViewer_SizeChanged);
        RunStep(
            "detach provider selection handler",
            () => ProvidersListView.SelectionChanged -=
                ProvidersListView_SelectionChanged);
        RunStep(
            "detach provider type handler",
            () => ProviderTypeComboBox.SelectionChanged -=
                ProviderTypeComboBox_SelectionChanged);
        RunStep(
            "detach endpoint handler",
            () => EndpointComboBox.SelectionChanged -=
                EndpointComboBox_SelectionChanged);
        RunStep(
            "detach authentication handler",
            () => AuthSchemeComboBox.SelectionChanged -=
                AuthSchemeComboBox_SelectionChanged);
        RunStep(
            "detach provider feedback handler",
            () => ProviderFeedbackInfoBar.Closed -=
                ProviderFeedbackInfoBar_Closed);
        RunStep(
            "detach page feedback handler",
            () => PageFeedbackInfoBar.Closed -= PageFeedbackInfoBar_Closed);
        RunStep("stop XAML bindings", Bindings.StopTracking);
        RunStep(
            "detach view-model handler",
            () => ViewModel.PropertyChanged -= ViewModel_PropertyChanged);
        RunStep(
            "abandon editor transition",
            AbandonEditorTransitionForTeardown);
        RunStep("cancel settings-view lifetime", _lifetimeCancellation.Cancel);

        _windowClosePreparationSucceeded = preparationSucceeded;
        return preparationSucceeded;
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
                $"AIPromptManager settings-view close teardown failed " +
                $"during '{stepName}': {exception}");
            return false;
        }
    }

    public async Task LoadAsync(
        CancellationToken cancellationToken = default)
    {
        using CancellationTokenSource linkedCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _lifetimeCancellation.Token);

        await ViewModel.LoadAsync(linkedCancellation.Token);

        if (_isWindowClosePrepared ||
            linkedCancellation.IsCancellationRequested)
        {
            return;
        }

        ClearApiKeyInput();
        SynchronizeSelectionControls();
        UpdateVisualState();
        _lastEditorOpen = ViewModel.IsEditorOpen;
        _hasCompletedInitialLoad = true;
    }

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        ApplyResponsiveLayout(RootGrid.ActualWidth);
        UpdateContentWidth();
        SynchronizeSelectionControls();
        UpdateVisualState();
    }

    private void RootGrid_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        PrepareForWindowClose();
    }

    private void RootGrid_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        ApplyResponsiveLayout(e.NewSize.Width);
        UpdateContentWidth();
    }

    private void PageScrollViewer_SizeChanged(
        object sender,
        SizeChangedEventArgs e)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        UpdateContentWidth();
        UpdateViewportMinHeight();
    }

    private async void AddProviderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked)
        {
            return;
        }

        int editorIntent = ++_editorIntentVersion;

        if (ViewModel.IsEditorOpen)
        {
            bool canLeave = await RequestLeaveAsync();

            if (IsInteractionBlocked ||
                editorIntent != _editorIntentVersion ||
                !canLeave)
            {
                return;
            }
        }

        if (IsInteractionBlocked ||
            editorIntent != _editorIntentVersion ||
            !ViewModel.BeginCreate())
        {
            return;
        }

        ClearApiKeyInput();
        SynchronizeSelectionControls();
        UpdateVisualState();
        ProviderTypeComboBox.Focus(FocusState.Programmatic);
    }

    private async void ProvidersListView_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (IsInteractionBlocked ||
            _isSynchronizingControls ||
            ProvidersListView.SelectedItem is not
                ProviderListItemViewModel provider)
        {
            return;
        }

        if (ViewModel.SelectedProvider?.Id == provider.Id)
        {
            return;
        }

        int editorIntent = ++_editorIntentVersion;

        if (ViewModel.IsEditorOpen)
        {
            bool canLeave = await RequestLeaveAsync();

            if (IsInteractionBlocked ||
                editorIntent != _editorIntentVersion)
            {
                return;
            }

            if (!canLeave)
            {
                SynchronizeSelectionControls();
                return;
            }
        }

        if (IsInteractionBlocked ||
            editorIntent != _editorIntentVersion ||
            !ViewModel.BeginEdit(provider.Id))
        {
            return;
        }

        ClearApiKeyInput();
        SynchronizeSelectionControls();
        UpdateVisualState();
    }

    private void ProviderTypeComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (IsInteractionBlocked ||
            _isSynchronizingControls ||
            ProviderTypeComboBox.SelectedItem is not
                ProviderPresetOptionViewModel preset)
        {
            return;
        }

        if (!ViewModel.SelectPreset(preset.Id))
        {
            return;
        }

        ClearApiKeyInput();
        SynchronizeSelectionControls();
        UpdateVisualState();
    }

    private void EndpointComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (IsInteractionBlocked ||
            _isSynchronizingControls ||
            EndpointComboBox.SelectedItem is not
                ProviderEndpointOptionViewModel endpoint)
        {
            return;
        }

        ViewModel.SelectEndpoint(endpoint.Id);
    }

    private void AuthSchemeComboBox_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (IsInteractionBlocked ||
            _isSynchronizingControls ||
            AuthSchemeComboBox.SelectedItem is not
                ProviderAuthSchemeOptionViewModel authScheme)
        {
            return;
        }

        ViewModel.SelectAuthScheme(authScheme.Value);
        UpdateVisualState();
    }

    private void AddModelButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked)
        {
            return;
        }

        ProviderModelDraftViewModel? model = ViewModel.AddModel();

        if (model is null)
        {
            return;
        }

        UpdateVisualState();
        ModelsItemsControl.StartBringIntoView();
    }

    private void RemoveModelButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked ||
            sender is not FrameworkElement element ||
            element.DataContext is not ProviderModelDraftViewModel model ||
            !ViewModel.RemoveModel(model))
        {
            return;
        }

        UpdateVisualState();

        if (!ViewModel.HasModels)
        {
            AddModelButton.Focus(FocusState.Programmatic);
        }
    }

    private void ApiKeyPasswordBox_PasswordChanged(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked || _isClearingPassword)
        {
            return;
        }

        ViewModel.SetApiKeyInputState(
            !string.IsNullOrEmpty(ApiKeyPasswordBox.Password));
        UpdateVisualState();
    }

    private void RemoveApiKeyButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked)
        {
            return;
        }

        ViewModel.MarkApiKeyForRemoval();
        ClearApiKeyInput();
        UpdateVisualState();
    }

    private async void SaveProviderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked)
        {
            return;
        }

        try
        {
            ProviderOperationOutcome outcome = await ViewModel.SaveAsync(
                ApiKeyPasswordBox.Password,
                _lifetimeCancellation.Token);

            if (IsInteractionBlocked)
            {
                return;
            }

            if (outcome.DidChange)
            {
                ClearApiKeyInput();
                SynchronizeSelectionControls();
                ProvidersChanged?.Invoke(this, EventArgs.Empty);
            }
            else if (!outcome.IsSuccess)
            {
                FocusFirstError();
            }

            UpdateVisualState();
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
    }

    private async void VerificationTestButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked ||
            _isVerificationDialogOpen ||
            !ViewModel.CanVerifyConnection)
        {
            return;
        }

        try
        {
            if (ViewModel.VerificationRequiresConfirmation)
            {
                bool isConfirmed =
                    await ShowVerificationConfirmationAsync();

                if (IsInteractionBlocked || !isConfirmed)
                {
                    return;
                }
            }

            if (IsInteractionBlocked ||
                !ViewModel.CanVerifyConnection)
            {
                return;
            }

            Task<ProviderOperationOutcome> verificationTask =
                ViewModel.VerifyConnectionAsync(
                    _lifetimeCancellation.Token);
            UpdateVisualState();

            if (ViewModel.CanCancelVerification)
            {
                VerificationCancelButton.Focus(FocusState.Programmatic);
            }

            ProviderOperationOutcome outcome = await verificationTask;

            if (IsInteractionBlocked)
            {
                return;
            }

            if (outcome.DidChange)
            {
                ClearApiKeyInput();
                SynchronizeSelectionControls();
                ProvidersChanged?.Invoke(this, EventArgs.Empty);
            }

            UpdateVisualState();

            if (ViewModel.CanVerifyConnection)
            {
                VerificationTestButton.Focus(FocusState.Programmatic);
            }
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
    }

    private async Task<bool> ShowVerificationConfirmationAsync()
    {
        if (_isVerificationDialogOpen ||
            IsInteractionBlocked ||
            XamlRoot is null)
        {
            return false;
        }

        _isVerificationDialogOpen = true;
        VerificationConfirmationDialog.XamlRoot = XamlRoot;

        try
        {
            ContentDialogResult result =
                await VerificationConfirmationDialog.ShowAsync();

            if (IsInteractionBlocked)
            {
                return false;
            }

            return result == ContentDialogResult.Primary;
        }
        finally
        {
            _isVerificationDialogOpen = false;
        }
    }

    private void VerificationCancelButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (ViewModel.CancelVerification())
        {
            UpdateVisualState();
        }
    }

    private async void CancelProviderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked)
        {
            return;
        }

        int editorIntent = ++_editorIntentVersion;
        bool canLeave = await RequestLeaveAsync();

        if (IsInteractionBlocked ||
            !canLeave ||
            editorIntent != _editorIntentVersion)
        {
            return;
        }

        DiscardChanges();

        if (ViewModel.HasProviders)
        {
            ProvidersListView.Focus(FocusState.Programmatic);
        }
        else
        {
            AddProviderButton.Focus(FocusState.Programmatic);
        }
    }

    public async Task<bool> RequestLeaveAsync(
        bool suppressEditorMotion = false)
    {
        if (_isWindowClosePrepared)
        {
            return false;
        }

        if (_pendingLeaveRequest is not null)
        {
            bool pendingResult = await _pendingLeaveRequest;
            return !_isWindowClosePrepared && pendingResult;
        }

        if (ViewModel.IsMutating ||
            _isDeleteDialogOpen ||
            _isVerificationDialogOpen)
        {
            return false;
        }

        if (!ViewModel.HasUnsavedChanges)
        {
            return true;
        }

        if (XamlRoot is null)
        {
            return false;
        }

        Task<bool> leaveTask = ShowDiscardChangesDialogAsync(
            suppressEditorMotion);
        _pendingLeaveRequest = leaveTask;

        try
        {
            bool result = await leaveTask;
            return !_isWindowClosePrepared && result;
        }
        finally
        {
            if (ReferenceEquals(_pendingLeaveRequest, leaveTask))
            {
                _pendingLeaveRequest = null;
            }
        }
    }

    private async Task<bool> ShowDiscardChangesDialogAsync(
        bool suppressEditorMotion)
    {
        if (_isWindowClosePrepared)
        {
            return false;
        }

        DiscardChangesDialog.XamlRoot = XamlRoot;
        ContentDialogResult result =
            await DiscardChangesDialog.ShowAsync();

        if (_isWindowClosePrepared)
        {
            return false;
        }

        if (result != ContentDialogResult.Primary)
        {
            return false;
        }

        DiscardChanges(suppressEditorMotion);
        return true;
    }

    public void DiscardChanges(bool suppressMotion = false)
    {
        _suppressNextEditorMotion = suppressMotion;
        ViewModel.CancelEdit();
        ClearApiKeyInput();
        SynchronizeSelectionControls();
        UpdateVisualState();
    }

    private async void DeleteProviderButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (IsInteractionBlocked ||
            _isDeleteDialogOpen ||
            !ViewModel.CanDelete ||
            ViewModel.SelectedProvider is not
                ProviderListItemViewModel provider ||
            XamlRoot is null)
        {
            return;
        }

        _isDeleteDialogOpen = true;
        DeleteProviderNameText.Text = $"“{provider.DisplayName}”";
        DeleteProviderDialog.XamlRoot = XamlRoot;

        try
        {
            ContentDialogResult dialogResult =
                await DeleteProviderDialog.ShowAsync();

            if (IsInteractionBlocked)
            {
                return;
            }

            if (dialogResult != ContentDialogResult.Primary)
            {
                return;
            }

            ProviderOperationOutcome outcome =
                await ViewModel.DeleteSelectedAsync(
                    _lifetimeCancellation.Token);

            if (IsInteractionBlocked)
            {
                return;
            }

            if (outcome.DidChange)
            {
                ClearApiKeyInput();
                SynchronizeSelectionControls();
                ProvidersChanged?.Invoke(this, EventArgs.Empty);
            }

            UpdateVisualState();
        }
        catch (OperationCanceledException)
            when (_lifetimeCancellation.IsCancellationRequested)
        {
        }
        finally
        {
            _isDeleteDialogOpen = false;

            if (!_isWindowClosePrepared)
            {
                DeleteProviderNameText.Text = string.Empty;
            }
        }
    }

    private void ProviderFeedbackInfoBar_Closed(
        InfoBar sender,
        InfoBarClosedEventArgs args)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        ViewModel.DismissFeedback();
    }

    private void PageFeedbackInfoBar_Closed(
        InfoBar sender,
        InfoBarClosedEventArgs args)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        ViewModel.DismissFeedback();
    }

    private void ViewModel_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        if (e.PropertyName is
            nameof(SettingsViewModel.SelectedProvider) or
            nameof(SettingsViewModel.SelectedPreset) or
            nameof(SettingsViewModel.SelectedEndpoint) or
            nameof(SettingsViewModel.SelectedProtocol) or
            nameof(SettingsViewModel.SelectedAuthScheme))
        {
            SynchronizeSelectionControls();
        }

        UpdateVisualState();
    }

    private void SynchronizeSelectionControls()
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        _isSynchronizingControls = true;

        try
        {
            ProvidersListView.SelectedItem = ViewModel.SelectedProvider;
            ProviderTypeComboBox.SelectedItem = ViewModel.SelectedPreset;
            EndpointComboBox.SelectedItem = ViewModel.SelectedEndpoint;
            AuthSchemeComboBox.SelectedItem =
                ViewModel.SelectedAuthScheme;
        }
        finally
        {
            _isSynchronizingControls = false;
        }
    }

    private void ClearApiKeyInput()
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        _isClearingPassword = true;

        try
        {
            ApiKeyPasswordBox.Password = string.Empty;
        }
        finally
        {
            _isClearingPassword = false;
        }
    }

    private void UpdateVisualState()
    {
        if (_isWindowClosePrepared)
        {
            return;
        }

        ProviderLoadingPanel.Visibility = ViewModel.IsLoading
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProviderEmptyPanel.Visibility =
            !ViewModel.IsLoading && ViewModel.HasNoProviders
                ? Visibility.Visible
                : Visibility.Collapsed;
        ProvidersListView.Visibility =
            !ViewModel.IsLoading && ViewModel.HasProviders
                ? Visibility.Visible
                : Visibility.Collapsed;

        UpdateEditorVisibility();
        DeleteProviderButton.Visibility =
            ViewModel.IsEditing && !ViewModel.IsVerifying
            ? Visibility.Visible
            : Visibility.Collapsed;
        VerificationCancelButton.Visibility = ViewModel.IsVerifying
            ? Visibility.Visible
            : Visibility.Collapsed;
        EndpointChoicePanel.Visibility =
            ViewModel.ShowEndpointChoice
                ? Visibility.Visible
                : Visibility.Collapsed;
        ApiKeySection.Visibility = ViewModel.ShowApiKeySection
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApiKeyHeaderPanel.Visibility = ViewModel.ShowApiKeyHeader
            ? Visibility.Visible
            : Visibility.Collapsed;
        ModelsEmptyPanel.Visibility = ViewModel.HasModels
            ? Visibility.Collapsed
            : Visibility.Visible;
        ModelsItemsControl.Visibility = ViewModel.HasModels
            ? Visibility.Visible
            : Visibility.Collapsed;
        DefaultModelComboBox.IsEnabled =
            ViewModel.CanEditFields && ViewModel.HasModels;
        SavingProgressRing.Visibility = ViewModel.IsSaving
            ? Visibility.Visible
            : Visibility.Collapsed;
        VerificationProgressRing.Visibility = ViewModel.IsVerifying
            ? Visibility.Visible
            : Visibility.Collapsed;
        VerificationProgressPanel.Visibility = ViewModel.IsVerifying
            ? Visibility.Visible
            : Visibility.Collapsed;
        ProviderFormPanel.Visibility =
            ViewModel.IsEditorOpen && ViewModel.SelectedPreset is not null
                ? Visibility.Visible
                : Visibility.Collapsed;
        ProviderFormPanel.IsEnabled = ViewModel.IsNotBusy;
        CancelPresetStepButton.Visibility =
            ViewModel.IsCreating && ViewModel.SelectedPreset is null
                ? Visibility.Visible
                : Visibility.Collapsed;

        ApiKeyPasswordBox.PlaceholderText =
            ViewModel.HasStoredApiKey
                ? "留空以保留已保存密钥"
                : ViewModel.IsApiKeyRequired
                    ? "输入 API 密钥"
                    : "可选 API 密钥";

        AutomationProperties.SetName(
            ConfigurationStatusBadge,
            ViewModel.ConfigurationStatusText);
        AutomationProperties.SetName(
            VerificationStatusBadge,
            ViewModel.ConnectionStatusText);
        AutomationProperties.SetName(
            VerificationCard,
            ViewModel.VerificationCardAutomationName);
        AutomationProperties.SetName(
            VerificationTestButton,
            ViewModel.VerificationAutomationName);
        AutomationProperties.SetName(
            VerificationProgressPanel,
            ViewModel.VerificationProgressAutomationName);
        AutomationProperties.SetName(
            VerificationCancelButton,
            ViewModel.VerificationCancelAutomationName);
        AutomationProperties.SetName(
            EmptyAddProviderButton,
            ViewModel.HasProviders
                ? "添加供应商"
                : "添加第一个供应商");

        UpdateFeedbackBars();
        UpdateErrorVisibility();
    }

    private void UpdateEditorVisibility()
    {
        bool? targetEditorOpen = ViewModel.IsLoading
            ? null
            : ViewModel.IsEditorOpen;
        bool stateChanged = targetEditorOpen != _lastEditorOpen;
        bool suppressMotion = _suppressNextEditorMotion;
        _suppressNextEditorMotion = false;

        if (!stateChanged)
        {
            return;
        }

        _lastEditorOpen = targetEditorOpen;

        if (!targetEditorOpen.HasValue)
        {
            ApplyEditorLoadingVisibilityImmediately();
            return;
        }

        if (!_hasCompletedInitialLoad ||
            RootGrid.XamlRoot is null ||
            suppressMotion)
        {
            ApplyEditorVisibilityImmediately(targetEditorOpen.Value);
            return;
        }

        StartEditorTransition(targetEditorOpen.Value);
    }

    private void ApplyEditorLoadingVisibilityImmediately()
    {
        CancelEditorTransition();
        OnboardingPanel.Visibility = Visibility.Collapsed;
        EditorSurface.Visibility = Visibility.Collapsed;
        OnboardingPanel.IsHitTestVisible = false;
        EditorSurface.IsHitTestVisible = false;
        AppMotion.SetVisualState(OnboardingPanel, 1d);
        AppMotion.SetVisualState(EditorSurface, 1d);
    }

    private void ApplyEditorVisibilityImmediately(bool targetEditorOpen)
    {
        CancelEditorTransition();

        FrameworkElement incoming = targetEditorOpen
            ? EditorSurface
            : OnboardingPanel;
        FrameworkElement outgoing = targetEditorOpen
            ? OnboardingPanel
            : EditorSurface;

        incoming.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = true;
        outgoing.Visibility = Visibility.Collapsed;
        outgoing.IsHitTestVisible = false;
        AppMotion.SetVisualState(incoming, 1d);
        AppMotion.SetVisualState(outgoing, 1d);
    }

    private void StartEditorTransition(bool targetEditorOpen)
    {
        FrameworkElement incoming = targetEditorOpen
            ? EditorSurface
            : OnboardingPanel;
        FrameworkElement outgoing = targetEditorOpen
            ? OnboardingPanel
            : EditorSurface;
        bool incomingWasVisible =
            incoming.Visibility == Visibility.Visible;

        CancellationTokenSource transitionCancellation =
            BeginEditorTransition(out long transitionVersion);

        if (!incomingWasVisible)
        {
            incoming.Visibility = Visibility.Visible;
            AppMotion.SetVisualState(
                incoming,
                0d,
                0d,
                AppMotion.PageOffset);
        }

        outgoing.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = true;
        outgoing.IsHitTestVisible = false;

        _ = RunEditorTransitionAsync(
            incoming,
            outgoing,
            targetEditorOpen,
            transitionVersion,
            transitionCancellation);
    }

    private async Task RunEditorTransitionAsync(
        FrameworkElement incoming,
        FrameworkElement outgoing,
        bool targetEditorOpen,
        long transitionVersion,
        CancellationTokenSource transitionCancellation)
    {
        try
        {
            await Task.WhenAll(
                AppMotion.AnimateAsync(
                    incoming,
                    1d,
                    durationMilliseconds:
                        AppMotion.EmphasizedDurationMilliseconds,
                    cancellationToken: transitionCancellation.Token),
                AppMotion.AnimateAsync(
                    outgoing,
                    0d,
                    targetTranslateY: -AppMotion.CardOffset,
                    durationMilliseconds:
                        AppMotion.StandardDurationMilliseconds,
                    isExit: true,
                    cancellationToken: transitionCancellation.Token));

            if (_isWindowClosePrepared ||
                !IsCurrentEditorTransition(
                    transitionVersion,
                    transitionCancellation,
                    targetEditorOpen))
            {
                return;
            }

            outgoing.Visibility = Visibility.Collapsed;
            incoming.Visibility = Visibility.Visible;
            incoming.IsHitTestVisible = true;
            outgoing.IsHitTestVisible = false;
            AppMotion.SetVisualState(incoming, 1d);
            AppMotion.SetVisualState(outgoing, 1d);
        }
        catch
        {
            if (IsCurrentEditorTransition(
                    transitionVersion,
                    transitionCancellation,
                    targetEditorOpen))
            {
                ApplyEditorVisibilityImmediately(targetEditorOpen);
            }
        }
        finally
        {
            if (ReferenceEquals(
                    _editorMotionCancellation,
                    transitionCancellation))
            {
                _editorMotionCancellation = null;
            }

            transitionCancellation.Dispose();
        }
    }

    private CancellationTokenSource BeginEditorTransition(
        out long transitionVersion)
    {
        transitionVersion = ++_editorMotionVersion;

        CancellationTokenSource? previous =
            _editorMotionCancellation;
        _editorMotionCancellation = null;
        previous?.Cancel();

        AppMotion.Supersede(OnboardingPanel);
        AppMotion.Supersede(EditorSurface);

        CancellationTokenSource current =
            CancellationTokenSource.CreateLinkedTokenSource(
                _lifetimeCancellation.Token);
        _editorMotionCancellation = current;
        return current;
    }

    private void CancelEditorTransition()
    {
        ++_editorMotionVersion;

        CancellationTokenSource? current =
            _editorMotionCancellation;
        _editorMotionCancellation = null;
        current?.Cancel();

        AppMotion.Supersede(OnboardingPanel);
        AppMotion.Supersede(EditorSurface);
    }

    private void AbandonEditorTransitionForTeardown()
    {
        ++_editorMotionVersion;

        CancellationTokenSource? current =
            _editorMotionCancellation;
        _editorMotionCancellation = null;

        AppMotion.AbandonForTeardown(OnboardingPanel);
        AppMotion.AbandonForTeardown(EditorSurface);
        current?.Cancel();
    }

    private bool IsCurrentEditorTransition(
        long transitionVersion,
        CancellationTokenSource transitionCancellation,
        bool targetEditorOpen)
    {
        return !_isWindowClosePrepared &&
            transitionVersion == _editorMotionVersion &&
            ReferenceEquals(
                _editorMotionCancellation,
                transitionCancellation) &&
            !transitionCancellation.IsCancellationRequested &&
            _lastEditorOpen == targetEditorOpen;
    }

    private void UpdateFeedbackBars()
    {
        InfoBarSeverity severity = ViewModel.FeedbackKind switch
        {
            SettingsFeedbackKind.Success => InfoBarSeverity.Success,
            SettingsFeedbackKind.Warning => InfoBarSeverity.Warning,
            SettingsFeedbackKind.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };

        bool showEditorFeedback =
            ViewModel.HasFeedback && ViewModel.IsEditorOpen;
        bool showPageFeedback =
            ViewModel.HasFeedback && !ViewModel.IsEditorOpen;

        ProviderFeedbackInfoBar.Severity = severity;
        ProviderFeedbackInfoBar.Title = ViewModel.FeedbackTitle;
        ProviderFeedbackInfoBar.Message = ViewModel.FeedbackMessage;
        ProviderFeedbackInfoBar.IsOpen = showEditorFeedback;

        PageFeedbackInfoBar.Severity = severity;
        PageFeedbackInfoBar.Title = ViewModel.FeedbackTitle;
        PageFeedbackInfoBar.Message = ViewModel.FeedbackMessage;
        PageFeedbackInfoBar.IsOpen = showPageFeedback;
    }

    private void UpdateErrorVisibility()
    {
        SetErrorVisibility(PresetErrorText, ViewModel.PresetError);
        SetErrorVisibility(
            DisplayNameErrorText,
            ViewModel.DisplayNameError);
        SetErrorVisibility(BaseUrlErrorText, ViewModel.BaseUrlError);
        SetErrorVisibility(
            AuthHeaderErrorText,
            ViewModel.AuthHeaderError);
        SetErrorVisibility(ApiKeyErrorText, ViewModel.ApiKeyError);
        SetErrorVisibility(ModelsErrorText, ViewModel.ModelsError);
        SetErrorVisibility(
            DefaultModelErrorText,
            ViewModel.DefaultModelError);
        SetErrorVisibility(HeadersErrorText, ViewModel.HeadersError);
        SetErrorVisibility(TimeoutErrorText, ViewModel.TimeoutError);
        SetErrorVisibility(RetriesErrorText, ViewModel.RetriesError);
    }

    private static void SetErrorVisibility(
        TextBlock errorText,
        string? message)
    {
        errorText.Visibility = string.IsNullOrWhiteSpace(message)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void FocusFirstError()
    {
        if (!string.IsNullOrWhiteSpace(ViewModel.PresetError))
        {
            ProviderTypeComboBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.DisplayNameError))
        {
            DisplayNameTextBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.BaseUrlError))
        {
            BaseUrlTextBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.AuthHeaderError))
        {
            ApiKeyHeaderTextBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.ApiKeyError))
        {
            ApiKeyPasswordBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.ModelsError))
        {
            ModelsItemsControl.StartBringIntoView();
            AddModelButton.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.DefaultModelError))
        {
            DefaultModelComboBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.HeadersError))
        {
            AdvancedExpander.IsExpanded = true;
            HeadersTextBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.TimeoutError))
        {
            AdvancedExpander.IsExpanded = true;
            TimeoutNumberBox.Focus(FocusState.Programmatic);
        }
        else if (!string.IsNullOrWhiteSpace(ViewModel.RetriesError))
        {
            AdvancedExpander.IsExpanded = true;
            RetriesNumberBox.Focus(FocusState.Programmatic);
        }
    }

    private void ApplyResponsiveLayout(double width)
    {
        bool isExtraWide = width > ContentMaxWidth;
        bool isWide = width >= 820;
        bool isNarrow = width < 640;

        _isExtraWideLayout = isExtraWide;

        ProviderColumn.Width = isExtraWide
            ? new GridLength(288)
            : isWide
                ? new GridLength(276)
                : new GridLength(1, GridUnitType.Star);
        WorkspaceGapColumn.Width = isExtraWide
            ? new GridLength(20)
            : isWide
                ? new GridLength(16)
                : new GridLength(0);
        EditorColumn.Width = isWide
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);

        ProviderEditorRow.Height = isWide && !isExtraWide
            ? new GridLength(1, GridUnitType.Star)
            : GridLength.Auto;
        WorkspaceMiddleRow.Height = new GridLength(0);
        StackedEditorRow.Height = isWide
            ? new GridLength(0)
            : GridLength.Auto;

        Grid.SetRow(ProviderPane, 0);
        Grid.SetColumn(ProviderPane, 0);
        Grid.SetRow(EditorHost, isWide ? 0 : 2);
        Grid.SetColumn(EditorHost, isWide ? 2 : 0);

        ProviderPane.MinHeight = isExtraWide
            ? ExtraWideProviderPaneMinHeight
            : 0;
        ProviderPane.MaxHeight = isExtraWide
            ? ExtraWideProviderPaneMaxHeight
            : double.PositiveInfinity;
        ProviderPane.VerticalAlignment = isExtraWide
            ? VerticalAlignment.Top
            : VerticalAlignment.Stretch;

        EditorHost.Margin = isWide
            ? new Thickness(0)
            : new Thickness(0, 18, 0, 0);
        if (isNarrow)
        {
            PageViewport.Padding = new Thickness(16, 18, 16, 28);
            PageTitleText.FontSize = 24;
            OnboardingPanel.Margin = new Thickness(16, 44, 16, 44);
        }
        else if (isWide)
        {
            PageViewport.Padding = new Thickness(28, 24, 28, 36);
            PageTitleText.FontSize = 28;
            OnboardingPanel.Margin = isExtraWide
                ? new Thickness(40, 48, 32, 40)
                : new Thickness(24, 72, 24, 72);
        }
        else
        {
            PageViewport.Padding = new Thickness(24, 22, 24, 32);
            PageTitleText.FontSize = 27;
            OnboardingPanel.Margin = new Thickness(20, 56, 20, 56);
        }

        ConfigureOnboardingPanel(isExtraWide);
        ConfigurePairedFields(
            ProtocolAuthSecondColumn,
            AuthSchemeFieldPanel,
            isNarrow);
        ConfigurePairedFields(
            EnableDefaultSecondColumn,
            MakeDefaultToggle,
            isNarrow);
        ConfigurePairedFields(
            TimingSecondColumn,
            RetriesFieldPanel,
            isNarrow);
        ConfigureProviderStatusBadges(width < 900);
        ConfigureEditorActions(isNarrow);
        UpdateViewportMinHeight();
    }

    private void UpdateContentWidth()
    {
        double availableWidth = PageScrollViewer.ActualWidth;
        if (availableWidth <= 0 ||
            double.IsNaN(availableWidth) ||
            double.IsInfinity(availableWidth))
        {
            availableWidth = RootGrid.ActualWidth;
        }

        if (availableWidth <= 0 ||
            double.IsNaN(availableWidth) ||
            double.IsInfinity(availableWidth))
        {
            return;
        }

        double contentWidth = Math.Min(
            availableWidth,
            ContentMaxWidth);
        PageViewport.Width = contentWidth;
    }

    private void ConfigureOnboardingPanel(bool isExtraWide)
    {
        HorizontalAlignment horizontalAlignment = isExtraWide
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Center;
        TextAlignment textAlignment = isExtraWide
            ? TextAlignment.Left
            : TextAlignment.Center;

        OnboardingPanel.MaxWidth = isExtraWide ? 480 : 440;
        OnboardingPanel.HorizontalAlignment = horizontalAlignment;
        OnboardingPanel.VerticalAlignment = VerticalAlignment.Top;
        OnboardingIconContainer.HorizontalAlignment = horizontalAlignment;
        OnboardingTitleText.HorizontalAlignment = horizontalAlignment;
        OnboardingTitleText.TextAlignment = textAlignment;
        OnboardingDescriptionText.HorizontalAlignment =
            horizontalAlignment;
        OnboardingDescriptionText.TextAlignment = textAlignment;
        EmptyAddProviderButton.HorizontalAlignment =
            horizontalAlignment;
    }

    private void UpdateViewportMinHeight()
    {
        double viewportHeight = Math.Max(
            0,
            PageScrollViewer.ActualHeight);
        PageViewport.MinHeight = viewportHeight;
        WorkspaceGrid.MinHeight = _isExtraWideLayout
            ? 0
            : Math.Max(
                0,
                viewportHeight -
                PageViewport.Padding.Top -
                PageViewport.Padding.Bottom);
    }

    private void ConfigureProviderStatusBadges(bool stacked)
    {
        Grid.SetRow(ConfigurationStatusBadge, 0);
        Grid.SetColumn(ConfigurationStatusBadge, 0);
        Grid.SetRow(VerificationStatusBadge, stacked ? 1 : 0);
        Grid.SetColumn(VerificationStatusBadge, stacked ? 0 : 1);
    }

    private void ConfigureEditorActions(bool stacked)
    {
        Grid.SetRow(SaveNoticeText, 0);
        Grid.SetColumn(SaveNoticeText, 0);
        Grid.SetColumnSpan(SaveNoticeText, stacked ? 3 : 1);

        Grid.SetRow(CancelProviderButton, stacked ? 1 : 0);
        Grid.SetColumn(CancelProviderButton, 1);
        CancelProviderButton.Margin = stacked
            ? new Thickness(0, 14, 0, 0)
            : new Thickness(16, 0, 0, 0);

        Grid.SetRow(SaveProviderButton, stacked ? 1 : 0);
        Grid.SetColumn(SaveProviderButton, 2);
        SaveProviderButton.Margin = stacked
            ? new Thickness(10, 14, 0, 0)
            : new Thickness(10, 0, 0, 0);
    }

    private static void ConfigurePairedFields(
        ColumnDefinition secondColumn,
        FrameworkElement secondField,
        bool stacked)
    {
        secondColumn.Width = stacked
            ? new GridLength(0)
            : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(secondField, stacked ? 1 : 0);
        Grid.SetColumn(secondField, stacked ? 0 : 1);
        secondField.Margin = stacked
            ? new Thickness(0, 12, 0, 0)
            : new Thickness(12, 0, 0, 0);
    }
}
