using AIPromptManager.Providers;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace AIPromptManager.Presentation;

internal enum ProviderVerificationTone
{
    Neutral,
    Success,
    Warning,
    Error
}

internal static class ProviderModelVerificationPresentation
{
    public static string GetStatusText(
        ProviderModelVerificationDto? verification)
    {
        return verification?.Outcome switch
        {
            null => "状态不可用",
            ProviderVerificationOutcome.Unverified => "尚未验证",
            ProviderVerificationOutcome.Succeeded => "连接可用",
            ProviderVerificationOutcome.CredentialsUnavailable => "缺少凭据",
            ProviderVerificationOutcome.AuthenticationFailed => "认证失败",
            ProviderVerificationOutcome.PermissionDenied => "权限不足",
            ProviderVerificationOutcome.EndpointOrModelNotFound =>
                "端点或模型不存在",
            ProviderVerificationOutcome.RateLimitedOrQuotaExceeded =>
                "已限流或额度不足",
            ProviderVerificationOutcome.TimedOut => "连接超时",
            ProviderVerificationOutcome.NetworkUnavailable => "网络不可用",
            ProviderVerificationOutcome.InvalidEndpoint => "端点无效",
            ProviderVerificationOutcome.RequestRejected => "请求被拒绝",
            ProviderVerificationOutcome.ServiceUnavailable => "服务不可用",
            ProviderVerificationOutcome.InvalidSuccessPayload => "响应无效",
            ProviderVerificationOutcome.ContentBlocked => "内容被拦截",
            ProviderVerificationOutcome.RemoteRequestFailed =>
                "远程请求失败",
            _ => "验证状态未知"
        };
    }

    public static ProviderVerificationTone GetTone(
        ProviderModelVerificationDto? verification)
    {
        return verification?.Outcome switch
        {
            ProviderVerificationOutcome.Succeeded =>
                ProviderVerificationTone.Success,
            ProviderVerificationOutcome.RateLimitedOrQuotaExceeded or
            ProviderVerificationOutcome.TimedOut or
            ProviderVerificationOutcome.NetworkUnavailable or
            ProviderVerificationOutcome.ServiceUnavailable or
            ProviderVerificationOutcome.RemoteRequestFailed =>
                ProviderVerificationTone.Warning,
            ProviderVerificationOutcome.CredentialsUnavailable or
            ProviderVerificationOutcome.AuthenticationFailed or
            ProviderVerificationOutcome.PermissionDenied or
            ProviderVerificationOutcome.EndpointOrModelNotFound or
            ProviderVerificationOutcome.InvalidEndpoint or
            ProviderVerificationOutcome.RequestRejected or
            ProviderVerificationOutcome.InvalidSuccessPayload or
            ProviderVerificationOutcome.ContentBlocked =>
                ProviderVerificationTone.Error,
            _ => ProviderVerificationTone.Neutral
        };
    }

    public static string GetDetailText(
        ProviderModelVerificationDto? verification)
    {
        if (verification is null ||
            verification.Outcome == ProviderVerificationOutcome.Unverified)
        {
            return "尚无持久化验证记录";
        }

        List<string> details = new();

        if (verification.LatencyMilliseconds is int latency && latency >= 0)
        {
            details.Add(
                $"{latency.ToString("N0", CultureInfo.CurrentCulture)} ms");
        }

        if (verification.CheckedAtUtc is DateTimeOffset checkedAt)
        {
            details.Add(
                checkedAt.ToLocalTime().ToString(
                    "yyyy-MM-dd HH:mm:ss",
                    CultureInfo.CurrentCulture));
        }

        return details.Count > 0
            ? string.Join(" · ", details)
            : "已完成验证，暂无延迟或时间数据";
    }
}

internal static class ProviderVerificationPresentation
{
    public static bool HasResult(ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);
        return verification.Outcome !=
            ProviderVerificationAggregateOutcome.Unverified;
    }

    public static string GetStatusText(
        ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return verification.Outcome switch
        {
            ProviderVerificationAggregateOutcome.Unverified =>
                "尚未验证",
            ProviderVerificationAggregateOutcome.Incomplete =>
                $"验证未完整 {verification.AttemptedModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.AllSucceeded
                when !verification.IsWorkbenchSupported =>
                $"全部可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount} · 工作台暂不支持",
            ProviderVerificationAggregateOutcome.AllSucceeded =>
                $"全部可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                $"部分可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.AllFailed =>
                $"验证未通过 0/{verification.TotalModelCount}",
            _ => "验证状态未知"
        };
    }

    public static string GetTitle(ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return verification.Outcome switch
        {
            ProviderVerificationAggregateOutcome.Unverified =>
                "尚未验证模型连接",
            ProviderVerificationAggregateOutcome.Incomplete =>
                "上次验证不完整",
            ProviderVerificationAggregateOutcome.AllSucceeded
                when !verification.IsWorkbenchSupported =>
                "全部模型可用 · 工作台暂不支持",
            ProviderVerificationAggregateOutcome.AllSucceeded =>
                "全部模型可用",
            ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                $"部分可用 {verification.SucceededModelCount}/" +
                $"{verification.TotalModelCount}",
            ProviderVerificationAggregateOutcome.AllFailed =>
                "没有模型通过验证",
            _ => "连接验证未完成"
        };
    }

    public static string GetMessage(
        ProviderVerificationSummaryDto verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return verification.Outcome switch
        {
            ProviderVerificationAggregateOutcome.Unverified =>
                "尚未发送真实请求。确认已保存配置后，可逐个验证全部模型。",
            ProviderVerificationAggregateOutcome.Incomplete =>
                $"上次只完成 {verification.AttemptedModelCount}/" +
                $"{verification.TotalModelCount} 个模型，结果保持中性；请重新验证完整批次。",
            ProviderVerificationAggregateOutcome.AllSucceeded
                when !verification.IsWorkbenchSupported =>
                $"已验证全部 {verification.TotalModelCount} 个模型可用，但当前协议尚不能用于工作台内容生成。",
            ProviderVerificationAggregateOutcome.AllSucceeded =>
                $"已串行验证全部 {verification.TotalModelCount} 个模型，每个模型最多发送一次极小真实请求。",
            ProviderVerificationAggregateOutcome.PartiallySucceeded =>
                $"已验证 {verification.TotalModelCount} 个模型，其中 {verification.SucceededModelCount} 个可用；请查看逐模型状态。",
            ProviderVerificationAggregateOutcome.AllFailed =>
                $"已尝试 {verification.AttemptedModelCount}/" +
                $"{verification.TotalModelCount} 个模型，没有模型通过验证；请查看逐模型状态。",
            _ => "无法识别连接验证结果。请检查配置后重新测试。"
        };
    }
}

