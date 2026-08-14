using AIPromptManager.Workspaces;
using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;

namespace AIPromptManager.Presentation;

public sealed class ProjectAgentTurnItemViewModel
{
    public ProjectAgentTurnItemViewModel(ProjectAgentTurnDto turn)
    {
        Turn = turn ?? throw new ArgumentNullException(nameof(turn));
    }

    public ProjectAgentTurnDto Turn { get; }

    public long Sequence => Turn.Sequence;

    public string AutomationId =>
        $"Workbench.Agent.History.Turn.{Sequence}";

    public string TargetLabel => Turn.Target.LabelSnapshot;

    public string UserInstruction => Turn.UserInstruction;

    public string AssistantSummary =>
        string.IsNullOrWhiteSpace(Turn.AssistantSummary)
            ? "Agent 未提供可展示的提案摘要。"
            : Turn.AssistantSummary;

    public string CreatedAtText =>
        Turn.CreatedAtUtc.ToLocalTime().ToString("MM-dd HH:mm");

    public string StateText => Turn.State switch
    {
        ProjectAgentTurnState.Requesting => "正在请求",
        ProjectAgentTurnState.ProposalReady => "提案待处理",
        ProjectAgentTurnState.Applied => "已应用",
        ProjectAgentTurnState.Discarded => "暂不修改",
        ProjectAgentTurnState.Expired => "已过期",
        ProjectAgentTurnState.Failed => "请求失败",
        ProjectAgentTurnState.Stale => "工作区已变化",
        _ => "状态未知"
    };

    public string ContextText
    {
        get
        {
            string context = Turn.ContextState ==
                    ProjectAgentContextState.UpstreamInvalidated
                ? "上游内容已变化，此记录仅供回看"
                : string.Empty;

            if (Turn.FailureCode is not ProjectWorkspaceErrorCode failureCode)
            {
                return context;
            }

            string failure = failureCode switch
            {
                ProjectWorkspaceErrorCode.ProviderNotConfigured =>
                    "失败原因：模型服务未配置",
                ProjectWorkspaceErrorCode.ProviderDisabled or
                ProjectWorkspaceErrorCode.ModelNotConfigured or
                ProjectWorkspaceErrorCode.ApiKeyUnavailable =>
                    "失败原因：模型服务配置不可用",
                ProjectWorkspaceErrorCode.RequestTimedOut =>
                    "失败原因：请求超时",
                ProjectWorkspaceErrorCode.RateLimited =>
                    "失败原因：请求受限",
                ProjectWorkspaceErrorCode.WorkspaceChanged =>
                    "失败原因：工作区已变化",
                ProjectWorkspaceErrorCode.AgentRequestInterrupted =>
                    "失败原因：请求被中断",
                ProjectWorkspaceErrorCode.ReasoningOverrideUnsupported =>
                    "失败原因：所选思考强度不受支持",
                _ => "失败原因：Agent 请求未完成"
            };

            return string.IsNullOrEmpty(context)
                ? failure
                : $"{context}；{failure}";
        }
    }

    public string AutomationName =>
        $"{TargetLabel}，{StateText}，{CreatedAtText}";
}

public enum AgentProposalCardChangeKind
{
    Unchanged,
    Modified,
    Added,
    Deleted
}

public sealed class AgentProposalFieldItemViewModel
{
    public AgentProposalFieldItemViewModel(
        string label,
        string value,
        bool isChanged)
    {
        Label = label;
        Value = string.IsNullOrWhiteSpace(value) ? "（空）" : value;
        IsChanged = isChanged;
    }

    public string Label { get; }

    public string Value { get; }

    public bool IsChanged { get; }

    public Visibility HighlightVisibility =>
        IsChanged ? Visibility.Visible : Visibility.Collapsed;

    public string AutomationName =>
        $"{Label}：{Value}{(IsChanged ? "，已变化" : string.Empty)}";
}

public sealed class AgentProposalCardItemViewModel
{
    public AgentProposalCardItemViewModel(
        string automationId,
        string title,
        AgentProposalCardChangeKind changeKind,
        IReadOnlyList<AgentProposalFieldItemViewModel> fields,
        string? impactText = null)
    {
        AutomationId = automationId;
        Title = title;
        ChangeKind = changeKind;
        Fields = fields;
        ImpactText = impactText ?? string.Empty;
    }

    public string AutomationId { get; }

    public string Title { get; }

    public AgentProposalCardChangeKind ChangeKind { get; }

    public IReadOnlyList<AgentProposalFieldItemViewModel> Fields { get; }

    public string ImpactText { get; }

    public string ChangeKindText => ChangeKind switch
    {
        AgentProposalCardChangeKind.Modified => "修改",
        AgentProposalCardChangeKind.Added => "新增",
        AgentProposalCardChangeKind.Deleted => "删除",
        _ => "保留"
    };

    public Visibility ImpactVisibility =>
        string.IsNullOrWhiteSpace(ImpactText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility DeletedVisibility =>
        ChangeKind == AgentProposalCardChangeKind.Deleted
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string AutomationName =>
        $"{Title}，{ChangeKindText}" +
        (string.IsNullOrWhiteSpace(ImpactText)
            ? string.Empty
            : $"，{ImpactText}");
}
