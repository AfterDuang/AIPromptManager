using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace AIPromptManager.Providers;

public static class BuiltInProviderCatalog
{
    private static readonly IReadOnlyList<ProviderPresetDto> Presets = CreatePresets();

    public static IReadOnlyList<ProviderPresetDto> GetPresets()
    {
        return Presets;
    }

    private static IReadOnlyList<ProviderPresetDto> CreatePresets()
    {
        ProviderPresetDto[] presets =
        [
            Preset(
                id: "openai",
                displayName: "OpenAI",
                description: "OpenAI 官方 API。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://api.openai.com/v1",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "anthropic",
                displayName: "Anthropic",
                description: "Anthropic Claude Messages API。",
                category: "官方服务",
                protocol: ProviderProtocol.AnthropicMessages,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://api.anthropic.com",
                authScheme: ProviderAuthScheme.ApiKeyHeader,
                apiKeyHeaderName: "x-api-key",
                defaultHeaders: Headers(("anthropic-version", "2023-06-01"))),
            Preset(
                id: "gemini",
                displayName: "Gemini",
                description: "Google Gemini 原生 API。",
                category: "官方服务",
                protocol: ProviderProtocol.GeminiNative,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://generativelanguage.googleapis.com/v1beta",
                authScheme: ProviderAuthScheme.ApiKeyHeader,
                apiKeyHeaderName: "x-goog-api-key"),
            Preset(
                id: "azure-openai",
                displayName: "Azure OpenAI",
                description: "Azure OpenAI 资源端点；保存配置时需替换资源名称。",
                category: "云平台",
                protocol: ProviderProtocol.AzureOpenAI,
                baseUrlMode: ProviderBaseUrlMode.Template,
                suggestedBaseUrl: "https://{resource-name}.openai.azure.com/openai/v1/",
                authScheme: ProviderAuthScheme.ApiKeyHeader,
                apiKeyHeaderName: "api-key",
                modelReferenceKind: ProviderModelReferenceKind.DeploymentName),
            Preset(
                id: "deepseek",
                displayName: "DeepSeek",
                description: "DeepSeek 官方 OpenAI-compatible API。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://api.deepseek.com",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "qwen-dashscope",
                displayName: "Qwen / DashScope",
                description: "阿里云百炼 DashScope OpenAI-compatible API；密钥与区域必须匹配。",
                category: "云平台",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.RegionChoice,
                suggestedBaseUrl: "https://dashscope.aliyuncs.com/compatible-mode/v1",
                endpointOptions: Endpoints(
                    ("cn-beijing", "中国（北京）", "https://dashscope.aliyuncs.com/compatible-mode/v1"),
                    ("ap-southeast-1", "新加坡", "https://dashscope-intl.aliyuncs.com/compatible-mode/v1"),
                    ("us-east-1", "美国（弗吉尼亚）", "https://dashscope-us.aliyuncs.com/compatible-mode/v1"),
                    ("cn-hongkong", "中国（香港）", "https://cn-hongkong.dashscope.aliyuncs.com/compatible-mode/v1")),
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "ark-doubao",
                displayName: "Ark / Doubao",
                description: "火山方舟 OpenAI-compatible API。",
                category: "云平台",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://ark.cn-beijing.volces.com/api/v3",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "moonshot-kimi",
                displayName: "Moonshot / Kimi",
                description: "Kimi OpenAI-compatible API；中国与国际密钥不可跨区域使用。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.RegionChoice,
                suggestedBaseUrl: "https://api.moonshot.cn/v1",
                endpointOptions: Endpoints(
                    ("china", "中国", "https://api.moonshot.cn/v1"),
                    ("international", "国际", "https://api.moonshot.ai/v1")),
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "glm",
                displayName: "GLM",
                description: "智谱开放平台 OpenAI-compatible API。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://open.bigmodel.cn/api/paas/v4/",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "minimax",
                displayName: "MiniMax",
                description: "MiniMax OpenAI-compatible API；中国与国际密钥需使用对应端点。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.RegionChoice,
                suggestedBaseUrl: "https://api.minimaxi.com/v1",
                endpointOptions: Endpoints(
                    ("china", "中国", "https://api.minimaxi.com/v1"),
                    ("international", "国际", "https://api.minimax.io/v1")),
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "openrouter",
                displayName: "OpenRouter",
                description: "OpenRouter 多供应商聚合 OpenAI-compatible API。",
                category: "聚合平台",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://openrouter.ai/api/v1",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "siliconflow",
                displayName: "SiliconFlow",
                description: "SiliconFlow OpenAI-compatible API，提供中国与国际端点。",
                category: "聚合平台",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.RegionChoice,
                suggestedBaseUrl: "https://api.siliconflow.cn/v1",
                endpointOptions: Endpoints(
                    ("china", "中国", "https://api.siliconflow.cn/v1"),
                    ("international", "国际", "https://api.siliconflow.com/v1")),
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "xai",
                displayName: "xAI",
                description: "xAI 官方 OpenAI-compatible API。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://api.x.ai/v1",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "mistral",
                displayName: "Mistral",
                description: "Mistral AI 官方 OpenAI-compatible API。",
                category: "官方服务",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://api.mistral.ai/v1",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "groq",
                displayName: "Groq",
                description: "GroqCloud OpenAI-compatible API。",
                category: "云平台",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "https://api.groq.com/openai/v1",
                authScheme: ProviderAuthScheme.Bearer),
            Preset(
                id: "ollama",
                displayName: "Ollama",
                description: "本机 Ollama 原生 API；默认不需要 API 密钥。",
                category: "本地服务",
                protocol: ProviderProtocol.OllamaNative,
                baseUrlMode: ProviderBaseUrlMode.Fixed,
                suggestedBaseUrl: "http://localhost:11434/api",
                authScheme: ProviderAuthScheme.None,
                modelReferenceKind: ProviderModelReferenceKind.OllamaModelName,
                requiresApiKey: false),
            Preset(
                id: "custom-openai-compatible",
                displayName: "自定义 OpenAI-compatible",
                description: "自定义 OpenAI-compatible 服务地址与鉴权方式。",
                category: "自定义",
                protocol: ProviderProtocol.OpenAICompatible,
                baseUrlMode: ProviderBaseUrlMode.Custom,
                suggestedBaseUrl: string.Empty,
                authScheme: ProviderAuthScheme.Bearer,
                requiresApiKey: false),
            Preset(
                id: "custom-anthropic",
                displayName: "自定义 Anthropic",
                description: "自定义 Anthropic Messages-compatible 服务地址与鉴权方式。",
                category: "自定义",
                protocol: ProviderProtocol.AnthropicMessages,
                baseUrlMode: ProviderBaseUrlMode.Custom,
                suggestedBaseUrl: string.Empty,
                authScheme: ProviderAuthScheme.ApiKeyHeader,
                apiKeyHeaderName: "x-api-key",
                defaultHeaders: Headers(("anthropic-version", "2023-06-01")),
                requiresApiKey: false),
            Preset(
                id: "custom-gemini",
                displayName: "自定义 Gemini",
                description: "自定义 Gemini-native 服务地址与鉴权方式。",
                category: "自定义",
                protocol: ProviderProtocol.GeminiNative,
                baseUrlMode: ProviderBaseUrlMode.Custom,
                suggestedBaseUrl: string.Empty,
                authScheme: ProviderAuthScheme.ApiKeyHeader,
                apiKeyHeaderName: "x-goog-api-key",
                requiresApiKey: false)
        ];

        HashSet<string> ids = new(StringComparer.Ordinal);

        foreach (ProviderPresetDto preset in presets)
        {
            if (!ids.Add(preset.Id))
            {
                throw new InvalidOperationException("内置供应商预设 ID 必须唯一。");
            }
        }

        return Array.AsReadOnly(presets);
    }

    private static ProviderPresetDto Preset(
        string id,
        string displayName,
        string description,
        string category,
        ProviderProtocol protocol,
        ProviderBaseUrlMode baseUrlMode,
        string suggestedBaseUrl,
        ProviderAuthScheme authScheme,
        string apiKeyHeaderName = "",
        ProviderModelReferenceKind modelReferenceKind = ProviderModelReferenceKind.ModelId,
        IReadOnlyList<ProviderEndpointOptionDto>? endpointOptions = null,
        IReadOnlyDictionary<string, string>? defaultHeaders = null,
        bool requiresApiKey = true)
    {
        return new ProviderPresetDto(
            Id: id,
            DisplayName: displayName,
            Description: description,
            Category: category,
            Protocol: protocol,
            BaseUrlMode: baseUrlMode,
            SuggestedBaseUrl: suggestedBaseUrl,
            EndpointOptions: endpointOptions ?? Array.Empty<ProviderEndpointOptionDto>(),
            AuthScheme: authScheme,
            ApiKeyHeaderName: apiKeyHeaderName,
            ModelReferenceKind: modelReferenceKind,
            DefaultHeaders: defaultHeaders ?? EmptyHeaders(),
            RequiresApiKey: requiresApiKey);
    }

    private static IReadOnlyList<ProviderEndpointOptionDto> Endpoints(
        params (string Id, string DisplayName, string BaseUrl)[] options)
    {
        ProviderEndpointOptionDto[] values = new ProviderEndpointOptionDto[options.Length];

        for (int index = 0; index < options.Length; index++)
        {
            (string id, string displayName, string baseUrl) = options[index];
            values[index] = new ProviderEndpointOptionDto(id, displayName, baseUrl);
        }

        return Array.AsReadOnly(values);
    }

    private static IReadOnlyDictionary<string, string> Headers(
        params (string Name, string Value)[] headers)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);

        foreach ((string name, string value) in headers)
        {
            values.Add(name, value);
        }

        return new ReadOnlyDictionary<string, string>(values);
    }

    private static IReadOnlyDictionary<string, string> EmptyHeaders()
    {
        return new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }
}
