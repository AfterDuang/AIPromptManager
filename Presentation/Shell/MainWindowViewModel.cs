using AIPromptManager.Agents;
using AIPromptManager.Projects;
using AIPromptManager.Providers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace AIPromptManager.Presentation;

public enum ProjectSortMode
{
    RecentlyCreated,
    NameAscending
}

public sealed class ProjectListItemViewModel
{
    public ProjectListItemViewModel(ProjectSummaryDto project)
    {
        ArgumentNullException.ThrowIfNull(project);

        Id = project.Id;
        Name = project.Name;
    }

    public Guid Id { get; }

    public string Name { get; }

    public string DeleteAutomationName => $"删除项目“{Name}”";
}

public sealed record ProjectActionOutcome(
    bool IsSuccess,
    ProjectErrorCode? ErrorCode)
{
    public static ProjectActionOutcome Success()
    {
        return new ProjectActionOutcome(true, null);
    }

    public static ProjectActionOutcome Failure(ProjectErrorCode errorCode)
    {
        return new ProjectActionOutcome(false, errorCode);
    }

    public static ProjectActionOutcome UnexpectedFailure()
    {
        return new ProjectActionOutcome(false, null);
    }
}

public enum StatusBarTone
{
    Neutral,
    Accent,
    Success,
    Warning,
    Error
}

public sealed record StatusBarItemPresentation(
    string Text,
    string AutomationName,
    string ToolTip,
    StatusBarTone Tone);

public static class MainStatusBarPresentation
{
    public static StatusBarItemPresentation CreateProviderStatus(
        ProviderResult<ProviderSettingsSnapshotDto> result)
    {
        if (!result.IsSuccess || result.Value is null)
        {
            return new StatusBarItemPresentation(
                "模型设置暂不可用",
                "模型设置暂不可用",
                "无法读取本地模型供应商设置。",
                StatusBarTone.Error);
        }

        ProviderSettingsSnapshotDto snapshot = result.Value;

        if (snapshot.Profiles.Count == 0)
        {
            return new StatusBarItemPresentation(
                "模型服务未配置",
                "模型服务未配置",
                "打开模型服务设置以添加供应商。",
                StatusBarTone.Neutral);
        }

        if (snapshot.DefaultProviderId is not Guid defaultProviderId)
        {
            return new StatusBarItemPresentation(
                "未设置默认供应商",
                "未设置默认模型供应商",
                $"已保存 {snapshot.Profiles.Count} 个供应商，但没有默认供应商。",
                StatusBarTone.Warning);
        }

        ProviderProfileDto? profile = snapshot.Profiles.FirstOrDefault(
            item => item.Id == defaultProviderId);

        if (profile is null)
        {
            return new StatusBarItemPresentation(
                "默认供应商不可用",
                "默认模型供应商不可用",
                "默认供应商引用已经失效，请在模型服务设置中重新选择。",
                StatusBarTone.Error);
        }

        ProviderModelDto? model = profile.Models.FirstOrDefault(item =>
            string.Equals(
                item.ModelId,
                profile.DefaultModelId,
                StringComparison.Ordinal));

        if (model is null)
        {
            return new StatusBarItemPresentation(
                "默认模型不可用",
                "默认模型不可用",
                "默认模型引用已经失效，请在模型服务设置中重新选择。",
                StatusBarTone.Error);
        }

        string modelName = string.IsNullOrWhiteSpace(model.DisplayName)
            ? profile.DefaultModelId
            : model.DisplayName!;
        string identity = $"{profile.DisplayName} / {modelName}";

        if (!profile.IsEnabled)
        {
            return new StatusBarItemPresentation(
                $"{identity} · 已停用",
                $"默认模型，{identity}，供应商已停用",
                CreateProviderToolTip(
                    profile,
                    modelName,
                    model.Verification,
                    "默认供应商已停用。"),
                StatusBarTone.Warning);
        }

        ProviderModelVerificationDto verification = model.Verification;
        (string summary, string detail, StatusBarTone tone) =
            DescribeModelVerification(verification);

        return new StatusBarItemPresentation(
            $"{identity} · {summary}",
            $"默认模型，{identity}，{summary}",
            CreateProviderToolTip(
                profile,
                modelName,
                verification,
                detail),
            tone);
    }

    public static StatusBarItemPresentation CreateWorkbenchProviderStatus(
        WorkbenchExecutionStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        string modelIdentity = string.Equals(
            status.ModelDisplayName,
            status.ModelId,
            StringComparison.Ordinal)
                ? status.ModelId
                : $"{status.ModelDisplayName} ({status.ModelId})";
        string identity =
            $"{status.ProviderDisplayName} / {modelIdentity}";
        string reasoning = $"思考：{status.ReasoningDisplayText}";
        (string verificationSummary,
         string verificationDetail,
         StatusBarTone verificationTone) =
            DescribeModelVerification(status.Verification);
        string checkedAt = status.Verification.CheckedAtUtc is
            DateTimeOffset checkedAtUtc
                ? checkedAtUtc.ToLocalTime().ToString(
                    "yyyy-MM-dd HH:mm:ss")
                : "尚未验证";

        return new StatusBarItemPresentation(
            $"{identity} · {reasoning} · {verificationSummary}",
            $"当前工作台模型，{identity}，{reasoning}，" +
                verificationSummary,
            $"供应商：{status.ProviderDisplayName}\n" +
                $"模型：{status.ModelDisplayName}（{status.ModelId}）\n" +
                $"{reasoning}\n" +
                $"上次验证：{checkedAt}\n" +
                verificationDetail + "\n" +
                "此选择仅作用于当前工作台会话，不会写回设置默认值。",
            verificationTone);
    }

    private static (
        string Summary,
        string Detail,
        StatusBarTone Tone)
        DescribeModelVerification(
            ProviderModelVerificationDto verification)
    {
        return verification.Outcome switch
        {
            ProviderVerificationOutcome.Succeeded
                when verification.LatencyMilliseconds is int latency =>
                ($"已验证 {latency} ms",
                 "连接验证成功。",
                 StatusBarTone.Success),
            ProviderVerificationOutcome.Succeeded =>
                ("已验证",
                 "连接验证成功。",
                 StatusBarTone.Success),
            ProviderVerificationOutcome.Unverified =>
                ("尚未验证",
                 "尚未对当前配置发送连接验证请求。",
                 StatusBarTone.Neutral),
            ProviderVerificationOutcome.CredentialsUnavailable =>
                ("缺少凭据",
                 "没有可用于验证的认证凭据。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.AuthenticationFailed =>
                ("认证失败",
                 "服务拒绝了当前认证凭据。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.PermissionDenied =>
                ("权限不足",
                 "认证成功，但当前凭据没有访问权限。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.EndpointOrModelNotFound =>
                ("端点或模型不存在",
                 "请检查服务地址与默认模型或部署名称。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.RateLimitedOrQuotaExceeded =>
                ("限流或额度不足",
                 "服务因限流或额度拒绝了验证请求。",
                 StatusBarTone.Warning),
            ProviderVerificationOutcome.TimedOut =>
                ("验证超时",
                 "服务没有在配置的超时时间内响应。",
                 StatusBarTone.Warning),
            ProviderVerificationOutcome.NetworkUnavailable =>
                ("网络不可用",
                 "无法与模型服务建立网络连接。",
                 StatusBarTone.Warning),
            ProviderVerificationOutcome.InvalidEndpoint =>
                ("端点无效",
                 "当前服务地址不符合安全连接要求。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.RequestRejected =>
                ("请求不兼容",
                 "服务拒绝了当前协议或模型参数。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.ServiceUnavailable =>
                ("服务暂不可用",
                 "模型服务返回了临时服务错误。",
                 StatusBarTone.Warning),
            ProviderVerificationOutcome.InvalidSuccessPayload =>
                ("响应格式不兼容",
                 "服务返回成功状态，但响应不符合所选协议。",
                 StatusBarTone.Error),
            ProviderVerificationOutcome.ContentBlocked =>
                ("验证内容被拦截",
                 "服务的内容策略阻止了验证响应。",
                 StatusBarTone.Warning),
            ProviderVerificationOutcome.RemoteRequestFailed =>
                ("验证失败",
                 "模型服务未完成验证请求。",
                 StatusBarTone.Error),
            _ =>
                ("验证失败",
                 "模型服务未完成验证请求。",
                 StatusBarTone.Error)
        };
    }

    public static StatusBarItemPresentation CreateRequestStatus(
        ProjectAgentRequestStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        return status.Activity switch
        {
            ProjectAgentRequestActivity.Requesting =>
                new StatusBarItemPresentation(
                    status.ActiveRequestCount > 1
                        ? $"模型请求中 · {status.ActiveRequestCount}"
                        : "模型请求中",
                    status.ActiveRequestCount > 1
                        ? $"正在执行 {status.ActiveRequestCount} 个模型请求"
                        : "正在执行模型请求",
                    "当前存在真实模型请求。此状态与连接验证分开。",
                    StatusBarTone.Accent),
            ProjectAgentRequestActivity.RecentFailure =>
                new StatusBarItemPresentation(
                    "上次模型请求失败",
                    "上次模型请求失败",
                    "最近完成的模型请求失败；下一次成功后会恢复为空闲。",
                    StatusBarTone.Error),
            _ =>
                new StatusBarItemPresentation(
                    "模型请求空闲",
                    "模型请求空闲",
                    "当前没有正在执行的模型请求。空闲不代表连接已经验证。",
                    StatusBarTone.Neutral)
        };
    }

    public static StatusBarItemPresentation?
        CreateReferenceImageTransferNotice(
            ReferenceImageTransferState state,
            string? message,
            bool hasLocalError)
    {
        if (state == ReferenceImageTransferState.Idle ||
            string.IsNullOrWhiteSpace(message) ||
            (state == ReferenceImageTransferState.Failed && hasLocalError))
        {
            return null;
        }

        StatusBarTone tone = state switch
        {
            ReferenceImageTransferState.Completed => StatusBarTone.Success,
            ReferenceImageTransferState.Cancelled => StatusBarTone.Neutral,
            ReferenceImageTransferState.DragOverRejected =>
                StatusBarTone.Warning,
            ReferenceImageTransferState.Failed => StatusBarTone.Error,
            _ => StatusBarTone.Accent
        };

        string text = message.Trim();
        return new StatusBarItemPresentation(
            text,
            $"应用提示，{text}",
            text,
            tone);
    }

    private static string CreateProviderToolTip(
        ProviderProfileDto profile,
        string modelName,
        ProviderModelVerificationDto verification,
        string detail)
    {
        string checkedAt = verification.CheckedAtUtc is
            DateTimeOffset checkedAtUtc
                ? checkedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                : "尚未验证";

        return $"供应商：{profile.DisplayName}\n" +
            $"模型：{modelName}\n" +
            $"协议：{profile.Protocol}\n" +
            $"上次验证：{checkedAt}\n" +
            detail;
    }
}

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly IProjectService _projectService;

    private bool _isLoading;
    private bool _isProjectCountAvailable;
    private bool _isCreating;
    private Guid? _deletingProjectId;
    private string? _errorMessage;
    private string _searchQuery = string.Empty;
    private ProjectSortMode _sortMode = ProjectSortMode.RecentlyCreated;

    public MainWindowViewModel(IProjectService projectService)
    {
        _projectService = projectService
            ?? throw new ArgumentNullException(nameof(projectService));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ProjectListItemViewModel> Projects { get; } = new();

    public ObservableCollection<ProjectListItemViewModel> VisibleProjects { get; } = new();

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(StatusBarProjectCountText));
            }
        }
    }

    public bool IsCreating
    {
        get => _isCreating;
        private set
        {
            if (SetProperty(ref _isCreating, value))
            {
                OnPropertyChanged(nameof(IsBusy));
            }
        }
    }

    public bool IsBusy => IsLoading || IsCreating;

    public int ProjectCount => Projects.Count;

    public string StatusBarProjectCountText => IsLoading
        ? "正在统计项目"
        : _isProjectCountAvailable
            ? $"{ProjectCount} 个项目"
            : "项目数暂不可用";

    public int VisibleProjectCount => VisibleProjects.Count;

    public bool HasProjects => ProjectCount > 0;

    public bool HasVisibleProjects => VisibleProjectCount > 0;

    public bool HasNoSearchResults =>
        HasProjects &&
        !HasVisibleProjects &&
        SearchQuery.Trim().Length > 0;

    public string ProjectCountText =>
        SearchQuery.Trim().Length == 0
            ? $"{ProjectCount} 个项目"
            : $"显示 {VisibleProjectCount} / {ProjectCount} 个项目";

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value ?? string.Empty))
            {
                RefreshVisibleProjects();
            }
        }
    }

    public ProjectSortMode SortMode
    {
        get => _sortMode;
        set
        {
            if (SetProperty(ref _sortMode, value))
            {
                RefreshVisibleProjects();
            }
        }
    }

    public Guid? DeletingProjectId
    {
        get => _deletingProjectId;
        private set => SetProperty(ref _deletingProjectId, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public async Task<bool> LoadProjectsAsync(
        CancellationToken cancellationToken = default)
    {
        _isProjectCountAvailable = false;
        IsLoading = true;
        OnPropertyChanged(nameof(StatusBarProjectCountText));
        ErrorMessage = null;

        try
        {
            IReadOnlyList<ProjectSummaryDto> projects = await _projectService
                .ListProjectsAsync(cancellationToken);

            Projects.Clear();

            foreach (ProjectSummaryDto project in projects)
            {
                Projects.Add(new ProjectListItemViewModel(project));
            }

            _isProjectCountAvailable = true;
            OnPropertyChanged(nameof(StatusBarProjectCountText));
            NotifyProjectsChanged();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ProjectStorageException exception)
        {
            Projects.Clear();
            NotifyProjectsChanged();
            ErrorMessage = MapStorageError(
                exception.ErrorCode,
                "无法从本机加载项目。");
            return false;
        }
        catch
        {
            Projects.Clear();
            NotifyProjectsChanged();
            ErrorMessage = "无法从本机加载项目，请重试。";
            return false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    public async Task<ProjectActionOutcome> CreateProjectAsync(
        string? name,
        CancellationToken cancellationToken = default)
    {
        if (IsCreating)
        {
            return ProjectActionOutcome.UnexpectedFailure();
        }

        IsCreating = true;
        ErrorMessage = null;

        try
        {
            ProjectResult<ProjectSummaryDto> result = await _projectService
                .CreateProjectAsync(
                    new CreateProjectCommand(name),
                    cancellationToken);

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                ProjectErrorCode errorCode = result.Error!.Code;

                if (IsStorageError(errorCode))
                {
                    ErrorMessage = MapStorageError(
                        errorCode,
                        "无法创建本地项目。");
                }

                return ProjectActionOutcome.Failure(errorCode);
            }

            Projects.Insert(0, new ProjectListItemViewModel(result.Value!));

            if (SearchQuery.Length > 0)
            {
                _searchQuery = string.Empty;
                OnPropertyChanged(nameof(SearchQuery));
            }

            NotifyProjectsChanged();
            return ProjectActionOutcome.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ErrorMessage = "暂时无法创建项目，请稍后重试。";
            return ProjectActionOutcome.UnexpectedFailure();
        }
        finally
        {
            IsCreating = false;
        }
    }

    public async Task<ProjectActionOutcome> DeleteProjectAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        if (DeletingProjectId is not null)
        {
            return ProjectActionOutcome.UnexpectedFailure();
        }

        DeletingProjectId = projectId;
        ErrorMessage = null;

        try
        {
            ProjectResult<ProjectSummaryDto> result = await _projectService
                .DeleteProjectAsync(projectId, cancellationToken);

            EnsureValidResult(result);

            if (!result.IsSuccess)
            {
                ProjectErrorCode errorCode = result.Error!.Code;

                if (errorCode == ProjectErrorCode.NotFound)
                {
                    RemoveProject(projectId);
                    ErrorMessage = "项目已不存在，列表已刷新。";
                }
                else if (IsStorageError(errorCode))
                {
                    ErrorMessage = MapStorageError(
                        errorCode,
                        "无法删除本地项目。");
                }

                return ProjectActionOutcome.Failure(errorCode);
            }

            RemoveProject(projectId);
            return ProjectActionOutcome.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            ErrorMessage = "暂时无法删除项目，请稍后重试。";
            return ProjectActionOutcome.UnexpectedFailure();
        }
        finally
        {
            DeletingProjectId = null;
        }
    }

    public void ClearSearch()
    {
        SearchQuery = string.Empty;
    }

    public void ClearError()
    {
        ErrorMessage = null;
    }

    public void RefreshVisibleProjects()
    {
        string query = SearchQuery.Trim();
        IEnumerable<ProjectListItemViewModel> projects = Projects;

        if (query.Length > 0)
        {
            projects = projects.Where(project =>
                project.Name.IndexOf(
                    query,
                    StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        if (SortMode == ProjectSortMode.NameAscending)
        {
            projects = projects.OrderBy(
                project => project.Name,
                StringComparer.CurrentCultureIgnoreCase);
        }

        VisibleProjects.Clear();

        foreach (ProjectListItemViewModel project in projects)
        {
            VisibleProjects.Add(project);
        }

        OnPropertyChanged(nameof(VisibleProjectCount));
        OnPropertyChanged(nameof(HasVisibleProjects));
        OnPropertyChanged(nameof(HasNoSearchResults));
        OnPropertyChanged(nameof(ProjectCountText));
    }

    private void RemoveProject(Guid projectId)
    {
        for (int index = 0; index < Projects.Count; index++)
        {
            if (Projects[index].Id != projectId)
            {
                continue;
            }

            Projects.RemoveAt(index);
            NotifyProjectsChanged();
            return;
        }
    }

    private void NotifyProjectsChanged()
    {
        OnPropertyChanged(nameof(ProjectCount));
        OnPropertyChanged(nameof(StatusBarProjectCountText));
        OnPropertyChanged(nameof(HasProjects));
        RefreshVisibleProjects();
    }

    private static bool IsStorageError(ProjectErrorCode errorCode)
    {
        return errorCode is
            ProjectErrorCode.StorageUnavailable or
            ProjectErrorCode.StorageCorrupted or
            ProjectErrorCode.UnsupportedStorageVersion;
    }

    private static string MapStorageError(
        ProjectErrorCode errorCode,
        string fallback)
    {
        return errorCode switch
        {
            ProjectErrorCode.StorageUnavailable =>
                "无法访问本地项目存储，操作未完成。",
            ProjectErrorCode.StorageCorrupted =>
                "项目存储数据已损坏；为避免覆盖，操作未完成。",
            ProjectErrorCode.UnsupportedStorageVersion =>
                "项目数据由较新版本创建，当前版本不会覆盖。",
            _ => fallback
        };
    }

    private static void EnsureValidResult(
        ProjectResult<ProjectSummaryDto> result)
    {
        bool isValidSuccess =
            result.IsSuccess &&
            result.Value is not null &&
            result.Error is null;

        bool isValidFailure =
            !result.IsSuccess &&
            result.Value is null &&
            result.Error is not null;

        if (!isValidSuccess && !isValidFailure)
        {
            throw new InvalidOperationException(
                "Project service returned an invalid result.");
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
}
