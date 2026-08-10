using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIPromptManager.Providers;
using AIPromptManager.Providers.Runtime;
using AIPromptManager.Workspaces;

namespace AIPromptManager.Agents;

public sealed class OpenAiCompatibleProjectAgent :
    IProjectAgentRequestStatusSource,
    IDisposable
{
    private const string ScriptSystemPrompt = """
        你是短视频脚本内容生成器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 title、durationSeconds、content。
        title 是单行字符串且不超过 120 字符；durationSeconds 是 1 到 600 的整数；
        content 是完整脚本文本且不超过 50000 字符。
        按 brief 使用的语言输出，内容应适合短视频，并体现时间节奏、旁白或对白与画面意图。
        """;

    private const string ShotSystemPrompt = """
        你是短视频分镜内容生成器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 shots、referenceAssetMappings；shots 是 1 到 100 个对象的数组。
        每个对象必须且只能包含 sequence、timeRange、description、prompt。
        sequence 必须从 1 开始连续递增；timeRange 必须使用 ASCII 的 start-ends 格式，
        例如 0-3.5s，且不超过 80 字符；description 不超过 8000 字符；prompt 不超过 20000 字符。
        第一段必须从 0 开始，所有时间范围必须按脚本时长连续覆盖且不重叠；每个独立 prompt 都要包含主体、动作、场景、
        构图或景别、镜头运动、光线、风格与跨镜头连续性信息。同一人物、服装、道具和地点跨镜头必须使用输入参考设定的一致名称。
        referenceAssetMappings 必须为每个输入参考设定输出且仅输出一个对象，每个对象必须且只能包含
        referenceAssetId、sourceShotSequences；referenceAssetId 必须原样使用输入 Guid，sourceShotSequences
        是使用该设定的镜头序号严格递增无重复数组，允许为空。不得新增、删除或修改参考设定。
        """;

    private const string ShotRevisionSystemPrompt = """
        你是短视频单镜头修订器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 description、prompt；description 不超过 8000 字符，
        prompt 不超过 20000 字符。只修改目标镜头的画面描述与提示词，不改动序号、
        时间范围或任何其他镜头；应用会在代码层保留这些不可变字段并校验完整分镜。
        """;

    private const string ReferenceAssetSystemPrompt = """
        你是短视频参考图设定提取器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 referenceAssets；referenceAssets 是 0 到 100 个对象的数组。
        每个对象必须且只能包含 sequence、kind、name、description、sourceShotSequences、prompt。
        sequence 必须从 1 开始连续递增；kind 只能是 character、outfit、prop、location、vehicle、
        creature、graphic、visualStyle、other；name 是不超过 120 字符的单行名称；description 不超过
        8000 字符；prompt 不超过 20000 字符；sourceShotSequences 在此阶段必须为空数组。
        必须综合 brief 和完整剧本，只提取整支短片为了保持视觉一致而需要先建立参考图的
        人物、服装、道具、场景、载具、生物、图形标识或全局风格。同一视觉身份跨镜头只输出一次并
        合并来源镜头；同一分类和名称不得重复。不要按镜头逐项生成，不要求覆盖每个镜头，也不要把
        临时动作、表情、镜头运动或普通光线变化拆成设定。prompt 应描述稳定设计展示而非复述剧情
        动作：人物、服装和道具倾向中性设定图，场景强调空间、材质和稳定地标。确实没有独立参考图
        需求时输出空数组。修订时保留未受修改要求影响的去重设定。
        """;

    private const string ReferenceAssetRevisionSystemPrompt = """
        你是短视频单张参考图设定修订器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 kind、name、description、prompt。kind 只能是 character、
        outfit、prop、location、vehicle、creature、graphic、visualStyle、other；name 是
        不超过 120 字符的单行名称；description 不超过 8000 字符；prompt 不超过 20000
        字符。只修改目标设定的上述内容；应用会在代码层保留其标识、序号、来源镜头和
        已导入参考图，并校验它与其他设定不重复。
        """;

    private const string SegmentStageSystemPrompt = """
        你是短视频生成段落内容编写器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 segments；segments 中每项必须且只能包含 id、sequence、generationDescription、cameraStylePrompt。
        必须为输入 plan 或 currentSegments 中每个段落恰好输出一项，并原样保留 id 与 sequence，顺序也必须一致。
        generationDescription 和 cameraStylePrompt 是用户可直接复制的正文，使用用户要求的语言；未指定时沿用输入剧本语言，保持简短、自然，不加列表标签或技术说明。
        generationDescription 应写成“生成一段 N 秒视频：……”这一类自然表达，其中 N 是该段 endSeconds 与 startSeconds 的差值；
        用一至三句话概括从开始到结束的连续画面、主体动作与必要衔接，不按镜头逐项罗列，不复述完整剧本、逐镜头描述或任何上游全文，且不超过 8000 字符。
        cameraStylePrompt 只写简洁的镜头语言与视觉风格，例如景别、构图、运镜、光线、色彩或节奏；不得重述剧情、主体设定或 generationDescription，且不超过 20000 字符。
        id 与 sequence 只用于 JSON 结构匹配。generationDescription 和 cameraStylePrompt 中严禁出现 Guid、JSON 字段名、内部标识或序号映射；
        也不得复制、拼接或引用完整原始 Shot.Prompt、参考设定 Prompt 或其他全量上下文。
        不得改变段落时间、镜头切片、参考设定引用、数量、顺序或标识。
        """;

    private const string SegmentRevisionSystemPrompt = """
        你是短视频单段生成内容修订器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 generationDescription、cameraStylePrompt。
        两个字段都是用户可直接复制的正文，必须为非空字符串；使用用户要求的语言，未指定时沿用输入剧本语言，保持简短、自然，不加列表标签或技术说明。
        generationDescription 应写成“生成一段 N 秒视频：……”这一类自然表达，其中 N 是目标段落 endSeconds 与 startSeconds 的差值；
        用一至三句话概括从开始到结束的连续画面、主体动作与必要衔接，不按镜头逐项罗列，不复述完整剧本、逐镜头描述或任何上游全文，且不超过 8000 字符。
        cameraStylePrompt 只写简洁的镜头语言与视觉风格，例如景别、构图、运镜、光线、色彩或节奏；不得重述剧情、主体设定或 generationDescription，且不超过 20000 字符。
        generationDescription 和 cameraStylePrompt 中严禁出现 Guid、JSON 字段名、内部标识或序号映射；
        也不得复制、拼接或引用完整原始 Shot.Prompt、参考设定 Prompt 或其他全量上下文。
        只修改目标段落的生成说明与镜头风格提示词，不得输出或改变任何结构字段。
        """;

    private const string ReferenceAssetStageRevisionSystemPrompt = """
        你是短视频参考图设定阶段修订器。你不能调用工具，也不能声称执行了外部操作。
        只输出一个 JSON 对象，不要输出 Markdown、代码围栏或解释。
        JSON 必须且只能包含 referenceAssets；referenceAssets 是 0 到 100 个对象的数组。
        每个对象必须且只能包含 id、sequence、kind、name、description、sourceShotSequences、prompt。
        现有设定必须原样使用输入 id；删除通过省略该 id 明确表达；新增设定的 id 必须为 null，
        应用会分配稳定 Guid。不得为同一个现有 id 输出多项，也不得编造非空 id。
        sequence 必须从 1 开始连续递增；kind 只能是 character、outfit、prop、location、vehicle、
        creature、graphic、visualStyle、other；name 是不超过 120 字符的单行名称；description 不超过
        8000 字符；prompt 不超过 20000 字符；sourceShotSequences 在此阶段必须为空数组。
        同一分类和名称不得重复；保留未受修改要求影响的设定。
        """;

    private readonly OpenAiCompatibleChatClient _chatClient;
    private readonly object _requestStatusGate = new();
    private ProjectAgentRequestStatus _requestStatus = new(
        0,
        ProjectAgentRequestActivity.Idle,
        0);
    private ProjectAgentRequestActivity _lastNonCancellationActivity =
        ProjectAgentRequestActivity.Idle;
    private EventHandler<ProjectAgentRequestStatusChangedEventArgs>?
        _statusChanged;
    private int _activeRequestCount;
    private bool _isDisposed;

    public OpenAiCompatibleProjectAgent(
        ProviderSettingsService providerSettingsService)
    {
        ArgumentNullException.ThrowIfNull(providerSettingsService);
        _chatClient = new OpenAiCompatibleChatClient(
            providerSettingsService);
    }

    internal OpenAiCompatibleProjectAgent(
        OpenAiCompatibleChatClient chatClient)
    {
        _chatClient = chatClient ??
            throw new ArgumentNullException(nameof(chatClient));
    }

    public ProjectAgentRequestStatus CurrentStatus
    {
        get
        {
            lock (_requestStatusGate)
            {
                return _requestStatus;
            }
        }
    }

    public event EventHandler<ProjectAgentRequestStatusChangedEventArgs>?
        StatusChanged
    {
        add
        {
            lock (_requestStatusGate)
            {
                if (!_isDisposed)
                {
                    _statusChanged += value;
                }
            }
        }
        remove
        {
            lock (_requestStatusGate)
            {
                _statusChanged -= value;
            }
        }
    }

    internal Task<ProjectContentAgentResult<ScriptDraftDto>>
        GenerateScriptAsync(
            string brief,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "generateScript");
            writer.WriteString("brief", brief);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            ScriptSystemPrompt,
            userPrompt,
            ParseScript,
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<ScriptDraftDto>>
        ReviseScriptAsync(
            string brief,
            ScriptDraftDto currentDraft,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "reviseScript");
            writer.WriteString("brief", brief);
            WriteScript(
                writer,
                "currentDraft",
                currentDraft);
            writer.WriteString(
                "revisionRequest",
                revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            ScriptSystemPrompt,
            userPrompt,
            ParseScript,
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<ShotBreakdownWithReferencesDto>>
        GenerateShotBreakdownAsync(
            ScriptDraftDto script,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(
                "operation",
                "generateShotBreakdown");
            WriteScript(writer, "script", script);
            WriteReferenceAssets(writer, "referenceAssets", referenceAssets);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            ShotSystemPrompt,
            userPrompt,
            value => ParseShotBreakdownWithReferences(
                value,
                script.DurationSeconds,
                referenceAssets),
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<ShotBreakdownWithReferencesDto>>
        ReviseShotBreakdownAsync(
            ScriptDraftDto script,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            IReadOnlyList<ShotDraftDto> currentDraft,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(
                "operation",
                "reviseShotBreakdown");
            WriteScript(writer, "script", script);
            WriteReferenceAssets(writer, "referenceAssets", referenceAssets);
            WriteShots(
                writer,
                "currentDraft",
                currentDraft);
            writer.WriteString(
                "revisionRequest",
                revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            ShotSystemPrompt,
            userPrompt,
            value => ParseShotBreakdownWithReferences(
                value,
                script.DurationSeconds,
                referenceAssets),
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<ShotDraftDto>>
        ReviseShotAsync(
            ScriptDraftDto script,
            IReadOnlyList<ShotDraftDto> shots,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            ShotDraftDto target,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "reviseShot");
            WriteScript(writer, "script", script);
            WriteShots(writer, "shots", shots);
            WriteReferenceAssets(writer, "referenceAssets", referenceAssets);
            WriteShot(writer, "target", target);
            writer.WriteString("revisionRequest", revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            ShotRevisionSystemPrompt,
            userPrompt,
            value => ParseShotRevision(
                value,
                script,
                shots,
                target),
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<
        IReadOnlyList<SegmentContentRevisionDto>>>
        GenerateSegmentBreakdownAsync(
            ScriptDraftDto script,
            IReadOnlyList<ShotDraftDto> shots,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            IReadOnlyList<SegmentDraftDto> plan,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "generateSegmentBreakdown");
            WriteScript(writer, "script", script);
            WriteShots(writer, "shots", shots);
            WriteReferenceAssets(writer, "referenceAssets", referenceAssets);
            WriteSegments(writer, "plan", plan);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync<IReadOnlyList<
            SegmentContentRevisionDto>>(
                SegmentStageSystemPrompt,
                userPrompt,
                value => ParseSegmentStageContent(value, plan),
                modelRequest,
                cancellationToken);
    }

    internal Task<ProjectContentAgentResult<
        IReadOnlyList<SegmentContentRevisionDto>>>
        ReviseSegmentsAsync(
            ScriptDraftDto script,
            IReadOnlyList<ShotDraftDto> shots,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            IReadOnlyList<SegmentDraftDto> currentSegments,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "reviseSegmentStage");
            WriteScript(writer, "script", script);
            WriteShots(writer, "shots", shots);
            WriteReferenceAssets(writer, "referenceAssets", referenceAssets);
            WriteSegments(writer, "currentSegments", currentSegments);
            writer.WriteString("revisionRequest", revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync<IReadOnlyList<
            SegmentContentRevisionDto>>(
                SegmentStageSystemPrompt,
                userPrompt,
                value => ParseSegmentStageContent(
                    value,
                    currentSegments),
                modelRequest,
                cancellationToken);
    }

    internal Task<ProjectContentAgentResult<SegmentContentRevisionDto>>
        ReviseSegmentAsync(
            ScriptDraftDto script,
            IReadOnlyList<ShotDraftDto> shots,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets,
            IReadOnlyList<SegmentDraftDto> segments,
            SegmentDraftDto target,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "reviseSegment");
            WriteScript(writer, "script", script);
            WriteShots(writer, "shots", shots);
            WriteReferenceAssets(writer, "referenceAssets", referenceAssets);
            WriteSegments(writer, "segments", segments);
            WriteSegment(writer, "target", target);
            writer.WriteString("revisionRequest", revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            SegmentRevisionSystemPrompt,
            userPrompt,
            value => ParseSegmentContent(value, target),
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<IReadOnlyList<ReferenceAssetPromptDto>>>
        GenerateReferenceAssetsAsync(
            string brief,
            ScriptDraftDto script,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(
                "operation",
                "generateReferenceAssets");
            writer.WriteString("brief", brief);
            WriteScript(writer, "script", script);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync<IReadOnlyList<ReferenceAssetPromptDto>>(
            ReferenceAssetSystemPrompt,
            userPrompt,
            value => ParseReferenceAssets(
                value,
                Array.Empty<ShotDraftDto>()),
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<IReadOnlyList<ReferenceAssetPromptDto>>>
        ReviseReferenceAssetsAsync(
            string brief,
            ScriptDraftDto script,
            IReadOnlyList<ReferenceAssetPromptDto> currentDraft,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString(
                "operation",
                "reviseReferenceAssets");
            writer.WriteString("brief", brief);
            WriteScript(writer, "script", script);
            WriteReferenceAssets(
                writer,
                "currentDraft",
                currentDraft);
            writer.WriteString(
                "revisionRequest",
                revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync<IReadOnlyList<ReferenceAssetPromptDto>>(
            ReferenceAssetStageRevisionSystemPrompt,
            userPrompt,
            value => ParseReferenceAssetStageRevision(
                value,
                currentDraft),
            modelRequest,
            cancellationToken);
    }

    internal Task<ProjectContentAgentResult<ReferenceAssetPromptDto>>
        ReviseReferenceAssetAsync(
            string brief,
            ScriptDraftDto script,
            IReadOnlyList<ReferenceAssetPromptDto> assets,
            ReferenceAssetPromptDto target,
            string revisionRequest,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken = default)
    {
        string userPrompt = WriteJson(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("operation", "reviseReferenceAsset");
            writer.WriteString("brief", brief);
            WriteScript(writer, "script", script);
            WriteReferenceAssets(writer, "assets", assets);
            WriteReferenceAsset(writer, "target", target);
            writer.WriteString("revisionRequest", revisionRequest);
            writer.WriteEndObject();
        });

        return CompleteAndParseAsync(
            ReferenceAssetRevisionSystemPrompt,
            userPrompt,
            value => ParseReferenceAssetRevision(
                value,
                Array.Empty<ShotDraftDto>(),
                assets,
                target),
            modelRequest,
            cancellationToken);
    }

    public void Dispose()
    {
        lock (_requestStatusGate)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _statusChanged = null;
        }

        _chatClient.Dispose();
    }

    private async Task<ProjectContentAgentResult<T>>
        CompleteAndParseAsync<T>(
            string systemPrompt,
            string userPrompt,
            Func<string, T?> parser,
            WorkbenchModelRequestSnapshot? modelRequest,
            CancellationToken cancellationToken)
        where T : class
    {
        RequestStarted();
        RequestCompletion completion = RequestCompletion.Failed;

        try
        {
            ChatCompletionResult chatResult =
                await _chatClient.CompleteAsync(
                    systemPrompt,
                    userPrompt,
                    modelRequest,
                    cancellationToken).ConfigureAwait(false);

            if (!chatResult.IsSuccess ||
                chatResult.Content is not string content)
            {
                return ProjectContentAgentResult<T>.Failed(
                    MapFailure(chatResult.Failure));
            }

            T? parsed = parser(content);

            if (parsed is null)
            {
                return ProjectContentAgentResult<T>.Failed(
                    ProjectContentAgentFailure.InvalidResponse);
            }

            completion = RequestCompletion.Succeeded;
            return ProjectContentAgentResult<T>.Success(parsed);
        }
        catch (OperationCanceledException)
        {
            completion = RequestCompletion.Canceled;
            throw;
        }
        finally
        {
            RequestCompleted(completion);
        }
    }

    private void RequestStarted()
    {
        ProjectAgentRequestStatus status;
        EventHandler<ProjectAgentRequestStatusChangedEventArgs>? handlers;

        lock (_requestStatusGate)
        {
            _activeRequestCount++;
            status = SetRequestStatusNoLock(
                ProjectAgentRequestActivity.Requesting);
            handlers = _isDisposed ? null : _statusChanged;
        }

        PublishRequestStatus(status, handlers);
    }

    private void RequestCompleted(RequestCompletion completion)
    {
        ProjectAgentRequestStatus status;
        EventHandler<ProjectAgentRequestStatusChangedEventArgs>? handlers;

        lock (_requestStatusGate)
        {
            _activeRequestCount--;

            if (completion == RequestCompletion.Succeeded)
            {
                _lastNonCancellationActivity =
                    ProjectAgentRequestActivity.Idle;
            }
            else if (completion == RequestCompletion.Failed)
            {
                _lastNonCancellationActivity =
                    ProjectAgentRequestActivity.RecentFailure;
            }

            ProjectAgentRequestActivity activity =
                _activeRequestCount > 0
                    ? ProjectAgentRequestActivity.Requesting
                    : _lastNonCancellationActivity;

            status = SetRequestStatusNoLock(activity);
            handlers = _isDisposed ? null : _statusChanged;
        }

        PublishRequestStatus(status, handlers);
    }

    private ProjectAgentRequestStatus SetRequestStatusNoLock(
        ProjectAgentRequestActivity activity)
    {
        _requestStatus = new ProjectAgentRequestStatus(
            _requestStatus.Version + 1,
            activity,
            _activeRequestCount);
        return _requestStatus;
    }

    private void PublishRequestStatus(
        ProjectAgentRequestStatus status,
        EventHandler<ProjectAgentRequestStatusChangedEventArgs>? handlers)
    {
        if (handlers is null)
        {
            return;
        }

        ProjectAgentRequestStatusChangedEventArgs args = new(status);

        foreach (EventHandler<ProjectAgentRequestStatusChangedEventArgs>
            handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, args);
            }
            catch (Exception)
            {
                // Status observers must not change the model request outcome.
            }
        }
    }

    private enum RequestCompletion
    {
        Succeeded,
        Failed,
        Canceled
    }

    private static ScriptDraftDto? ParseScript(string content)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(
                    root,
                    "title",
                    "durationSeconds",
                    "content") ||
                !TryGetString(root, "title", out string title) ||
                !TryGetInt32(
                    root,
                    "durationSeconds",
                    out int durationSeconds) ||
                !TryGetString(
                    root,
                    "content",
                    out string scriptContent))
            {
                return null;
            }

            ScriptDraftDto candidate = new(
                title,
                durationSeconds,
                scriptContent);

            return ProjectWorkspaceValidation.ValidateScript(
                    candidate,
                    out ScriptDraftDto? validated) is null
                ? validated
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<ShotDraftDto>? ParseShots(
        string content,
        int expectedDurationSeconds)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(root, "shots") ||
                !root.TryGetProperty(
                    "shots",
                    out JsonElement values) ||
                values.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<ShotDraftDto> candidates = [];

            foreach (JsonElement value in values.EnumerateArray())
            {
                if (!HasExactProperties(
                        value,
                        "sequence",
                        "timeRange",
                        "description",
                        "prompt") ||
                    !TryGetInt32(
                        value,
                        "sequence",
                        out int sequence) ||
                    !TryGetString(
                        value,
                        "timeRange",
                        out string timeRange) ||
                    !TryGetString(
                        value,
                        "description",
                        out string description) ||
                    !TryGetString(
                        value,
                        "prompt",
                        out string prompt))
                {
                    return null;
                }

                candidates.Add(new ShotDraftDto(
                    sequence,
                    timeRange,
                    description,
                    prompt));
            }

            return ProjectWorkspaceValidation.ValidateShots(
                    candidates,
                    out IReadOnlyList<ShotDraftDto> validated,
                    expectedDurationSeconds) is null
                ? validated
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ShotBreakdownWithReferencesDto?
        ParseShotBreakdownWithReferences(
            string content,
            int expectedDurationSeconds,
            IReadOnlyList<ReferenceAssetPromptDto> referenceAssets)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(
                    root,
                    "shots",
                    "referenceAssetMappings") ||
                !root.TryGetProperty("shots", out JsonElement shotValues) ||
                shotValues.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty(
                    "referenceAssetMappings",
                    out JsonElement mappingValues) ||
                mappingValues.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<ShotDraftDto> candidates = [];
            foreach (JsonElement value in shotValues.EnumerateArray())
            {
                if (!HasExactProperties(
                        value,
                        "sequence",
                        "timeRange",
                        "description",
                        "prompt") ||
                    !TryGetInt32(value, "sequence", out int sequence) ||
                    !TryGetString(value, "timeRange", out string timeRange) ||
                    !TryGetString(value, "description", out string description) ||
                    !TryGetString(value, "prompt", out string prompt))
                {
                    return null;
                }

                candidates.Add(new ShotDraftDto(
                    sequence,
                    timeRange,
                    description,
                    prompt));
            }

            if (ProjectWorkspaceValidation.ValidateShots(
                    candidates,
                    out IReadOnlyList<ShotDraftDto> shots,
                    expectedDurationSeconds) is not null)
            {
                return null;
            }

            HashSet<Guid> expectedIds = referenceAssets
                .Select(value => value.Id)
                .ToHashSet();
            Dictionary<Guid, IReadOnlyList<int>> mappings = [];

            foreach (JsonElement value in mappingValues.EnumerateArray())
            {
                if (!HasExactProperties(
                        value,
                        "referenceAssetId",
                        "sourceShotSequences") ||
                    !TryGetString(
                        value,
                        "referenceAssetId",
                        out string assetIdText) ||
                    !Guid.TryParse(assetIdText, out Guid assetId) ||
                    !expectedIds.Contains(assetId) ||
                    mappings.ContainsKey(assetId) ||
                    !TryGetInt32Array(
                        value,
                        "sourceShotSequences",
                        out IReadOnlyList<int> sourceSequences) ||
                    !ShotSequencesAreValid(sourceSequences, shots.Count))
                {
                    return null;
                }

                mappings.Add(
                    assetId,
                    Array.AsReadOnly(sourceSequences.ToArray()));
            }

            if (mappings.Count != expectedIds.Count)
            {
                return null;
            }

            return new ShotBreakdownWithReferencesDto(shots, mappings);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool ShotSequencesAreValid(
        IReadOnlyList<int> values,
        int shotCount)
    {
        int previous = 0;
        for (int index = 0; index < values.Count; index++)
        {
            int value = values[index];
            if (value <= 0 || value > shotCount ||
                (index > 0 && value <= previous))
            {
                return false;
            }

            previous = value;
        }

        return true;
    }

    private static ShotDraftDto? ParseShotRevision(
        string content,
        ScriptDraftDto script,
        IReadOnlyList<ShotDraftDto> shots,
        ShotDraftDto target)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;
            int targetIndex = target.Sequence - 1;

            if (!HasExactProperties(root, "description", "prompt") ||
                !TryGetString(root, "description", out string description) ||
                !TryGetString(root, "prompt", out string prompt) ||
                targetIndex < 0 ||
                targetIndex >= shots.Count ||
                !ShotEquals(shots[targetIndex], target))
            {
                return null;
            }

            ShotDraftDto[] candidates = new ShotDraftDto[shots.Count];

            for (int index = 0; index < shots.Count; index++)
            {
                candidates[index] = shots[index];
            }

            candidates[targetIndex] = new ShotDraftDto(
                target.Sequence,
                target.TimeRange,
                description,
                prompt);

            return ProjectWorkspaceValidation.ValidateShots(
                    candidates,
                    out IReadOnlyList<ShotDraftDto> validated,
                    script.DurationSeconds) is null
                ? validated[targetIndex]
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<SegmentContentRevisionDto>?
        ParseSegmentStageContent(
            string content,
            IReadOnlyList<SegmentDraftDto> plan)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(root, "segments") ||
                !root.TryGetProperty(
                    "segments",
                    out JsonElement values) ||
                values.ValueKind != JsonValueKind.Array ||
                values.GetArrayLength() != plan.Count)
            {
                return null;
            }

            SegmentContentRevisionDto[] result =
                new SegmentContentRevisionDto[plan.Count];
            int index = 0;

            foreach (JsonElement value in values.EnumerateArray())
            {
                SegmentDraftDto expected = plan[index];

                if (!HasExactProperties(
                        value,
                        "id",
                        "sequence",
                        "generationDescription",
                        "cameraStylePrompt") ||
                    !TryGetString(value, "id", out string idText) ||
                    !Guid.TryParse(idText, out Guid id) ||
                    id != expected.Id ||
                    !TryGetInt32(value, "sequence", out int sequence) ||
                    sequence != expected.Sequence ||
                    !TryGetString(
                        value,
                        "generationDescription",
                        out string generationDescription) ||
                    !TryGetString(
                        value,
                        "cameraStylePrompt",
                        out string cameraStylePrompt) ||
                    ProjectWorkspaceValidation.ValidateSegmentContent(
                        generationDescription,
                        cameraStylePrompt,
                        out generationDescription,
                        out cameraStylePrompt) is not null)
                {
                    return null;
                }

                result[index] = new SegmentContentRevisionDto(
                    id,
                    sequence,
                    generationDescription,
                    cameraStylePrompt);
                index++;
            }

            return Array.AsReadOnly(result);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static SegmentContentRevisionDto? ParseSegmentContent(
        string content,
        SegmentDraftDto target)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(
                    root,
                    "generationDescription",
                    "cameraStylePrompt") ||
                !TryGetString(
                    root,
                    "generationDescription",
                    out string generationDescription) ||
                !TryGetString(
                    root,
                    "cameraStylePrompt",
                    out string cameraStylePrompt) ||
                ProjectWorkspaceValidation.ValidateSegmentContent(
                    generationDescription,
                    cameraStylePrompt,
                    out generationDescription,
                    out cameraStylePrompt) is not null)
            {
                return null;
            }

            return new SegmentContentRevisionDto(
                target.Id,
                target.Sequence,
                generationDescription,
                cameraStylePrompt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<ReferenceAssetPromptDto>? ParseReferenceAssets(
        string content,
        IReadOnlyList<ShotDraftDto> sourceShots)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(root, "referenceAssets") ||
                !root.TryGetProperty(
                    "referenceAssets",
                    out JsonElement values) ||
                values.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            List<ReferenceAssetPromptDto> candidates = [];

            foreach (JsonElement value in values.EnumerateArray())
            {
                if (!HasExactProperties(
                        value,
                        "sequence",
                        "kind",
                        "name",
                        "description",
                        "sourceShotSequences",
                        "prompt") ||
                    !TryGetInt32(
                        value,
                        "sequence",
                        out int sequence) ||
                    !TryGetString(
                        value,
                        "kind",
                        out string kindText) ||
                    !TryParseReferenceAssetKind(
                        kindText,
                        out ReferenceAssetKind kind) ||
                    !TryGetString(
                        value,
                        "name",
                        out string name) ||
                    !TryGetString(
                        value,
                        "description",
                        out string description) ||
                    !TryGetInt32Array(
                        value,
                        "sourceShotSequences",
                        out IReadOnlyList<int> sourceShotSequences) ||
                    !TryGetString(
                        value,
                        "prompt",
                        out string prompt))
                {
                    return null;
                }

                candidates.Add(new ReferenceAssetPromptDto(
                    Guid.NewGuid(),
                    sequence,
                    kind,
                    name,
                    description,
                    sourceShotSequences,
                    prompt,
                    Array.Empty<ReferenceImageAttachmentDto>()));
            }

            return ProjectWorkspaceValidation.ValidateReferenceAssets(
                    candidates,
                    sourceShots,
                    out IReadOnlyList<ReferenceAssetPromptDto> validated) is null
                ? validated
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ReferenceAssetPromptDto? ParseReferenceAssetRevision(
        string content,
        IReadOnlyList<ShotDraftDto> shots,
        IReadOnlyList<ReferenceAssetPromptDto> assets,
        ReferenceAssetPromptDto target)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;
            int targetIndex = -1;

            for (int index = 0; index < assets.Count; index++)
            {
                if (assets[index].Id == target.Id)
                {
                    targetIndex = index;
                    break;
                }
            }

            if (!HasExactProperties(
                    root,
                    "kind",
                    "name",
                    "description",
                    "prompt") ||
                !TryGetString(root, "kind", out string kindText) ||
                !TryParseReferenceAssetKind(
                    kindText,
                    out ReferenceAssetKind kind) ||
                !TryGetString(root, "name", out string name) ||
                !TryGetString(
                    root,
                    "description",
                    out string description) ||
                !TryGetString(root, "prompt", out string prompt) ||
                targetIndex < 0 ||
                !ProjectWorkspaceValidation.ReferenceAssetsEqual(
                    new[] { assets[targetIndex] },
                    new[] { target }))
            {
                return null;
            }

            ReferenceAssetPromptDto[] candidates =
                new ReferenceAssetPromptDto[assets.Count];

            for (int index = 0; index < assets.Count; index++)
            {
                candidates[index] = assets[index];
            }

            candidates[targetIndex] = new ReferenceAssetPromptDto(
                target.Id,
                target.Sequence,
                kind,
                name,
                description,
                target.SourceShotSequences,
                prompt,
                target.ReferenceImages);

            return ProjectWorkspaceValidation.ValidateReferenceAssets(
                    candidates,
                    shots,
                    out IReadOnlyList<ReferenceAssetPromptDto> validated) is null
                ? validated[targetIndex]
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<ReferenceAssetPromptDto>?
        ParseReferenceAssetStageRevision(
            string content,
            IReadOnlyList<ReferenceAssetPromptDto> currentAssets)
    {
        try
        {
            using JsonDocument document = ParseDocument(content);
            JsonElement root = document.RootElement;

            if (!HasExactProperties(root, "referenceAssets") ||
                !root.TryGetProperty(
                    "referenceAssets",
                    out JsonElement values) ||
                values.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            Dictionary<Guid, ReferenceAssetPromptDto> existing =
                currentAssets.ToDictionary(value => value.Id);
            HashSet<Guid> usedExistingIds = [];
            List<ReferenceAssetPromptDto> candidates = [];

            foreach (JsonElement value in values.EnumerateArray())
            {
                if (!HasExactProperties(
                        value,
                        "id",
                        "sequence",
                        "kind",
                        "name",
                        "description",
                        "sourceShotSequences",
                        "prompt") ||
                    !TryGetInt32(value, "sequence", out int sequence) ||
                    !TryGetString(value, "kind", out string kindText) ||
                    !TryParseReferenceAssetKind(
                        kindText,
                        out ReferenceAssetKind kind) ||
                    !TryGetString(value, "name", out string name) ||
                    !TryGetString(
                        value,
                        "description",
                        out string description) ||
                    !TryGetInt32Array(
                        value,
                        "sourceShotSequences",
                        out IReadOnlyList<int> sourceShotSequences) ||
                    sourceShotSequences.Count != 0 ||
                    !TryGetString(value, "prompt", out string prompt))
                {
                    return null;
                }

                JsonElement idElement = value.GetProperty("id");
                Guid id;
                IReadOnlyList<ReferenceImageAttachmentDto> images;

                if (idElement.ValueKind == JsonValueKind.Null)
                {
                    id = Guid.NewGuid();
                    images = Array.Empty<ReferenceImageAttachmentDto>();
                }
                else if (idElement.ValueKind == JsonValueKind.String &&
                    Guid.TryParse(idElement.GetString(), out id) &&
                    existing.TryGetValue(id, out ReferenceAssetPromptDto? old) &&
                    usedExistingIds.Add(id))
                {
                    images = old.ReferenceImages;
                }
                else
                {
                    return null;
                }

                candidates.Add(new ReferenceAssetPromptDto(
                    id,
                    sequence,
                    kind,
                    name,
                    description,
                    Array.Empty<int>(),
                    prompt,
                    images));
            }

            return ProjectWorkspaceValidation.ValidateReferenceAssets(
                    candidates,
                    Array.Empty<ShotDraftDto>(),
                    out IReadOnlyList<ReferenceAssetPromptDto> validated) is null
                ? validated
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonDocument ParseDocument(string content)
    {
        return JsonDocument.Parse(
            content,
            new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 32
            });
    }

    private static bool HasExactProperties(
        JsonElement value,
        params string[] expectedNames)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        HashSet<string> found = new(StringComparer.Ordinal);

        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (!found.Add(property.Name) ||
                Array.IndexOf(expectedNames, property.Name) < 0)
            {
                return false;
            }
        }

        return found.Count == expectedNames.Length;
    }

    private static bool TryGetString(
        JsonElement value,
        string propertyName,
        out string result)
    {
        result = string.Empty;

        if (!value.TryGetProperty(
                propertyName,
                out JsonElement property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? text = property.GetString();

        if (text is null)
        {
            return false;
        }

        result = text;
        return true;
    }

    private static bool TryGetInt32(
        JsonElement value,
        string propertyName,
        out int result)
    {
        result = default;

        return value.TryGetProperty(
                propertyName,
                out JsonElement property) &&
            property.ValueKind == JsonValueKind.Number &&
            property.TryGetInt32(out result);
    }

    private static bool TryGetInt32Array(
        JsonElement value,
        string propertyName,
        out IReadOnlyList<int> result)
    {
        result = Array.Empty<int>();

        if (!value.TryGetProperty(
                propertyName,
                out JsonElement property) ||
            property.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        List<int> values = [];

        foreach (JsonElement item in property.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number ||
                !item.TryGetInt32(out int parsed))
            {
                return false;
            }

            values.Add(parsed);
        }

        result = values.AsReadOnly();
        return true;
    }

    private static bool TryParseReferenceAssetKind(
        string value,
        out ReferenceAssetKind kind)
    {
        kind = value switch
        {
            "character" => ReferenceAssetKind.Character,
            "outfit" => ReferenceAssetKind.Outfit,
            "prop" => ReferenceAssetKind.Prop,
            "location" => ReferenceAssetKind.Location,
            "vehicle" => ReferenceAssetKind.Vehicle,
            "creature" => ReferenceAssetKind.Creature,
            "graphic" => ReferenceAssetKind.Graphic,
            "visualStyle" => ReferenceAssetKind.VisualStyle,
            "other" => ReferenceAssetKind.Other,
            _ => default
        };

        return value is
            "character" or
            "outfit" or
            "prop" or
            "location" or
            "vehicle" or
            "creature" or
            "graphic" or
            "visualStyle" or
            "other";
    }

    private static string GetReferenceAssetKindName(
        ReferenceAssetKind kind)
    {
        return kind switch
        {
            ReferenceAssetKind.Character => "character",
            ReferenceAssetKind.Outfit => "outfit",
            ReferenceAssetKind.Prop => "prop",
            ReferenceAssetKind.Location => "location",
            ReferenceAssetKind.Vehicle => "vehicle",
            ReferenceAssetKind.Creature => "creature",
            ReferenceAssetKind.Graphic => "graphic",
            ReferenceAssetKind.VisualStyle => "visualStyle",
            _ => "other"
        };
    }

    private static bool ShotEquals(
        ShotDraftDto left,
        ShotDraftDto right)
    {
        return left.Sequence == right.Sequence &&
            string.Equals(
                left.TimeRange,
                right.TimeRange,
                StringComparison.Ordinal) &&
            string.Equals(
                left.Description,
                right.Description,
                StringComparison.Ordinal) &&
            string.Equals(
                left.Prompt,
                right.Prompt,
                StringComparison.Ordinal);
    }

    private static string WriteJson(
        Action<Utf8JsonWriter> write)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteScript(
        Utf8JsonWriter writer,
        string propertyName,
        ScriptDraftDto script)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("title", script.Title);
        writer.WriteNumber(
            "durationSeconds",
            script.DurationSeconds);
        writer.WriteString("content", script.Content);
        writer.WriteEndObject();
    }

    private static void WriteShot(
        Utf8JsonWriter writer,
        string propertyName,
        ShotDraftDto shot)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteNumber("sequence", shot.Sequence);
        writer.WriteString("timeRange", shot.TimeRange);
        writer.WriteString("description", shot.Description);
        writer.WriteString("prompt", shot.Prompt);
        writer.WriteEndObject();
    }

    private static void WriteShots(
        Utf8JsonWriter writer,
        string propertyName,
        IReadOnlyList<ShotDraftDto> shots)
    {
        writer.WriteStartArray(propertyName);

        foreach (ShotDraftDto shot in shots)
        {
            writer.WriteStartObject();
            writer.WriteNumber("sequence", shot.Sequence);
            writer.WriteString("timeRange", shot.TimeRange);
            writer.WriteString(
                "description",
                shot.Description);
            writer.WriteString("prompt", shot.Prompt);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteSegments(
        Utf8JsonWriter writer,
        string propertyName,
        IReadOnlyList<SegmentDraftDto> segments)
    {
        writer.WriteStartArray(propertyName);

        foreach (SegmentDraftDto segment in segments)
        {
            WriteSegmentValue(writer, segment);
        }

        writer.WriteEndArray();
    }

    private static void WriteSegment(
        Utf8JsonWriter writer,
        string propertyName,
        SegmentDraftDto segment)
    {
        writer.WriteStartObject(propertyName);
        WriteSegmentProperties(writer, segment);
        writer.WriteEndObject();
    }

    private static void WriteSegmentValue(
        Utf8JsonWriter writer,
        SegmentDraftDto segment)
    {
        writer.WriteStartObject();
        WriteSegmentProperties(writer, segment);
        writer.WriteEndObject();
    }

    private static void WriteSegmentProperties(
        Utf8JsonWriter writer,
        SegmentDraftDto segment)
    {
        writer.WriteString("id", segment.Id);
        writer.WriteNumber("sequence", segment.Sequence);
        writer.WriteNumber("startSeconds", segment.StartSeconds);
        writer.WriteNumber("endSeconds", segment.EndSeconds);
        writer.WriteString(
            "generationDescription",
            segment.GenerationDescription);
        writer.WriteStartArray("shotSlices");

        foreach (SegmentShotSliceDto slice in segment.ShotSlices)
        {
            writer.WriteStartObject();
            writer.WriteNumber("shotSequence", slice.ShotSequence);
            writer.WriteNumber("startSeconds", slice.StartSeconds);
            writer.WriteNumber("endSeconds", slice.EndSeconds);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteString("cameraStylePrompt", segment.CameraStylePrompt);
        writer.WriteStartArray("referenceAssetIds");

        foreach (Guid referenceAssetId in segment.ReferenceAssetIds)
        {
            writer.WriteStringValue(referenceAssetId);
        }

        writer.WriteEndArray();
    }

    private static void WriteReferenceAssets(
        Utf8JsonWriter writer,
        string propertyName,
        IReadOnlyList<ReferenceAssetPromptDto> referenceAssets)
    {
        writer.WriteStartArray(propertyName);

        foreach (ReferenceAssetPromptDto referenceAsset in referenceAssets)
        {
            writer.WriteStartObject();
            writer.WriteString("id", referenceAsset.Id);
            writer.WriteNumber("sequence", referenceAsset.Sequence);
            writer.WriteString(
                "kind",
                GetReferenceAssetKindName(referenceAsset.Kind));
            writer.WriteString("name", referenceAsset.Name);
            writer.WriteString("description", referenceAsset.Description);
            writer.WriteStartArray("sourceShotSequences");

            foreach (int sourceShotSequence in
                referenceAsset.SourceShotSequences)
            {
                writer.WriteNumberValue(sourceShotSequence);
            }

            writer.WriteEndArray();
            writer.WriteString("prompt", referenceAsset.Prompt);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteReferenceAsset(
        Utf8JsonWriter writer,
        string propertyName,
        ReferenceAssetPromptDto referenceAsset)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("id", referenceAsset.Id);
        writer.WriteNumber("sequence", referenceAsset.Sequence);
        writer.WriteString(
            "kind",
            GetReferenceAssetKindName(referenceAsset.Kind));
        writer.WriteString("name", referenceAsset.Name);
        writer.WriteString("description", referenceAsset.Description);
        writer.WriteStartArray("sourceShotSequences");

        foreach (int sourceShotSequence in
            referenceAsset.SourceShotSequences)
        {
            writer.WriteNumberValue(sourceShotSequence);
        }

        writer.WriteEndArray();
        writer.WriteString("prompt", referenceAsset.Prompt);
        writer.WriteEndObject();
    }

    private static ProjectContentAgentFailure MapFailure(
        ChatCompletionFailure? failure)
    {
        return failure switch
        {
            ChatCompletionFailure.ProviderNotConfigured =>
                ProjectContentAgentFailure.ProviderNotConfigured,
            ChatCompletionFailure.ProviderDisabled =>
                ProjectContentAgentFailure.ProviderDisabled,
            ChatCompletionFailure.ModelNotConfigured =>
                ProjectContentAgentFailure.ModelNotConfigured,
            ChatCompletionFailure.ReasoningOverrideUnsupported =>
                ProjectContentAgentFailure.ReasoningOverrideUnsupported,
            ChatCompletionFailure.ApiKeyUnavailable =>
                ProjectContentAgentFailure.ApiKeyUnavailable,
            ChatCompletionFailure.UnsupportedProtocol =>
                ProjectContentAgentFailure.UnsupportedProviderProtocol,
            ChatCompletionFailure.InvalidEndpoint =>
                ProjectContentAgentFailure.InvalidProviderEndpoint,
            ChatCompletionFailure.TimedOut =>
                ProjectContentAgentFailure.RequestTimedOut,
            ChatCompletionFailure.RateLimited =>
                ProjectContentAgentFailure.RateLimited,
            ChatCompletionFailure.RemoteRequestFailed =>
                ProjectContentAgentFailure.RemoteRequestFailed,
            ChatCompletionFailure.InvalidResponse =>
                ProjectContentAgentFailure.InvalidResponse,
            _ => ProjectContentAgentFailure.ProviderSettingsUnavailable
        };
    }
}

