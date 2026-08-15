# AIPromptManager 项目上下文

最后更新：2026-08-15

## 1. 项目目标与当前状态

`AIPromptManager` 是面向 AI 短视频制作人员的 Windows 桌面端提示词与项目工作流管理工具。当前产品以“项目中心 + 固定工作台 + 独立设置窗口”为主结构，使用固定深色、接近 Codex 桌面端的 WinUI 3 界面。

项目中心仍是完整且独立的项目管理入口，负责创建、删除、搜索、排序、计数、显式打开和双击打开项目。左侧固定“工作台”是并行入口，不替代项目中心的新建项目能力：没有当前项目时进入临时剧本工作台；已有当前项目时回到该项目工作台。

工作台在同一可缩放、可平移且可滚动的横向画布中呈现短视频生产链路：剧本、canonical 参考图设定、逐镜头分镜和段落拆分依次从左向右排列；画布外可停靠右侧创作 Agent 面板，收起后面板完全退出布局并把宽度还给画布。每个镜头、参考设定和生成段落都是独立完整卡片；Agent 先生成只读候选提案，只有用户选择“应用修改”才写入目标卡片。阶段之间只显示固定的阶段箭头，不绘制卡片到卡片的动态关系线；镜头卡直接列出关联参考设定名称，参考设定卡直接列出使用它的镜头编号。参考图设定描述人物、服装、道具、地点、载具、风格等需要保持一致的视觉资产，不再使用旧版“每个镜头一张图片提示词”的产品语义。用户可以为参考设定导入自己的 PNG/JPEG 参考图片。

上游内容可以重新打开编辑。重新编辑剧本会清空参考设定、分镜及其本地图片副本；重新编辑参考设定会保留剧本、参考设定及其图片，清空分镜和全部镜头关联并恢复参考设定文字编辑。回退本身不调用模型，用户再次确认上游后才按检查点重新生成后续链路。

项目元数据、完整工作台和参考图片附件持久化到项目目录；供应商配置使用当前 Windows 用户 DPAPI 整体加密。应用保留原有默认项目与供应商路径，并允许用户选择父目录，在下次启动时把两类数据统一迁移到其下的 `AIPromptManager` 目录；迁移校验成功前继续使用原位置，旧数据不会自动删除。工作台真实生成目前只支持已启用的 OpenAI-compatible 供应商和非流式 `/chat/completions`：每个新工作台先读取设置中的默认供应商、默认模型和默认思考行为，用户可在工作台顶栏仅为当前进程中的该工作台临时切换供应商模型与思考强度；切换不写回设置、不进入项目文件，新建工作台仍从设置默认值初始化。供应商设置可用一次极小真实请求分别验证 OpenAI-compatible、Anthropic Messages、Gemini Native、Azure OpenAI 和 Ollama Native，界面不伪造连接成功、模型可用性或生成结果。

## 2. 技术基线

- 解决方案：`AIPromptManager.slnx`
- 项目：`AIPromptManager.csproj`
- 应用类型：WinUI 3 桌面应用；解决方案只包含托管主项目
- 语言与运行时：C# / `.NET 8`
- 目标框架：`net8.0-windows10.0.19041.0`
- 最低 Windows 版本：`10.0.17763.0`
- 平台：x86、x64、ARM64
- 主要依赖：
  - `Microsoft.WindowsAppSDK` 2.3.1
  - `Microsoft.Windows.SDK.BuildTools` 10.0.28000.2270
- 启动配置：同一套 `Debug + x86/x64/ARM64` 同时支持 `AIPromptManager (Package)` 与 `AIPromptManager (Unpackaged)`，普通 Build/F5 不设置全局 `PublishProfile`。项目在 `.csproj.user` 已加载后按当前 `ActiveDebugProfile` 解析启动模式：Package 求值为 `WindowsPackageType=MSIX` 并生成/部署包清单，Unpackaged 求值为 `WindowsPackageType=None` 并由 Windows App SDK bootstrapper 启动；命令行/CI 的普通 Debug 默认为 Unpackaged，需要构建 Package Debug 时显式传入 `-p:AIPromptManagerDebugLaunchMode=Package`。Release 文件系统发布仍由对应 `pubxml` 独立控制
- 发布配置：x86、x64、ARM64 文件系统发布配置仅在 Visual Studio 或命令行显式选择时加载；`win-x64.pubxml` 直接生成微软 SDK 标准的 unpackaged、self-contained x64 文件夹发布，`AIPromptManager.exe` 与 DLL、WinMD、PRI、Assets 和语言资源保持 SDK 原生相对布局；trimming、single-file 与 ReadyToRun 均关闭
- 项目不包含自制 AppHost、第二个启动器或 `runtime/` 文件图重写；portable ZIP 只是对标准 SDK 发布目录做外层封装，不改变应用启动链、业务代码、持久化 schema 或 MSIX 能力。

## 3. 已批准的产品与数据契约

### 3.1 项目中心与固定工作台

- 项目摘要公开不可变的 `Id: Guid` 和 `Name: string`。
- 名称创建前执行 `Trim()`；裁剪后必须为 1–80 个字符且不能包含 CR/LF。
- 重名判断使用 `StringComparer.OrdinalIgnoreCase`；创建与重名判断是原子操作。
- 项目中心的“新建项目”入口、删除入口、显式“打开”按钮和双击打开全部保留。
- 项目中心新建项目继续走 `IProjectService.CreateProjectAsync`，创建一个 `Brief` 阶段的真实项目；它不会被固定“工作台”路径替代。
- 固定“工作台”在没有当前项目时只显示手工剧本卡，用户填写标题、时长和正文。
- 临时剧本确认时先调用 `CreateProjectFromScriptAsync`，按剧本标题创建并持久化真实 `ScriptDraft` 项目，然后才调用 Agent 生成参考设定。
- 如果后续模型请求失败，已创建的真实项目与手工剧本仍保留，不回退为临时状态，也不伪造分镜。
- 删除只按项目 `Id` 执行；删除确认属于 UI 职责。

### 3.2 工作台阶段与单卡行为

阶段依次为：

```text
Brief → ScriptDraft → ReferenceAssetsDraft → ShotDraft → SegmentDraft
```

- `Brief`：真实项目最初的需求输入区。
- `ScriptDraft`：剧本包含标题、1–600 秒时长和正文。
- `ReferenceAssetsDraft`：每张参考图设定有稳定 Guid、连续序号、类型、名称、描述、生成提示词和 0–8 张参考图片；在分镜生成前来源镜头集合为空。
- `ShotDraft`：每个镜头有独立卡片，包含连续序号、`start-ends` 时间范围、描述和镜头提示词。镜头必须从 0 秒开始、连续且无重叠地覆盖剧本总时长；生成分镜时同时生成参考设定使用映射并原子回填来源镜头。
- `SegmentDraft`：用户在分镜阶段为当前项目填写 1–600 秒的视频模型单次生成上限；确定性分段器优先使用镜头边界，只在单镜头自身超过上限时创建内部切片，并生成连续覆盖整部短片的段落。段落卡持久化时间、镜头切片和 canonical 参考设定引用，可直接编辑生成描述、画面段落和镜头风格提示词；画面段落作为独立内容保存，不改变切片结构。
- 参考图设定类型包括 `Character`、`Outfit`、`Prop`、`Location`、`Vehicle`、`Creature`、`Graphic`、`VisualStyle` 和 `Other`。
- 同一类型与名称按大小写无关去重；进入最终分镜阶段后，来源镜头必须存在、严格递增且不重复。
- 参考图设定允许 0–100 项；0 项是合法完成态。
- 剧本、单个镜头、单张参考设定、单个段落以及四个完整阶段均可作为 Agent 修订目标；单卡与阶段选择互斥，后选目标替换前一目标。目标身份与当时的显示名称快照进入会话历史，目标后来删除或同序号重建时不得把旧历史重新绑定到新目标。
- 直接编辑采用 500ms 防抖自动保存；右侧 Agent 输入框中的未发送要求不进入项目文件。
- Agent 修订采用 `PrepareRevisionAsync` → `ApplyRevisionAsync` / `DiscardRevisionAsync` 两段式流程。Prepare 只生成候选并持久化会话状态，不修改工作台内容；Apply 完成业务校验和乐观修订号核对后才原子写入目标；Discard 只解决会话提案，不改工作台。阶段级提案以一份完整候选、一个 turn 和一次原子提交处理，任一卡片或关联无效时全部拒绝，成功时 `WorkspaceRevision` 只递增一次。
- 模型超时、限流、配置缺失、响应无效、提案过期、工作台已变化或存储失败时保留当前编辑，不创建部分下游、不伪造成功。

### 3.3 多对多工作台画布与参考图片

- 主工作区固定为从左到右的“剧本 → 参考设定 → 分镜 → 段落拆分”拓扑：剧本只显示一份，全部 canonical 参考设定、镜头和段落各自在所属阶段组成纵向卡片列；完整编辑卡片不会退化为蓝图节点。
- 每份 canonical 参考设定在画布中只显示一次。`SourceShotSequences` 定义镜头与参考设定的多对多关系：一个镜头可以连接多张参考设定，一张参考设定也可以由多个镜头共享；项目 DTO、Agent 命令和持久化仍只保存一份参考设定数据。
- 四个阶段之间仅显示三个固定、不可交互且不随选择变化的阶段连接器：“生成参考设定”“生成分镜”和“拆分连续段落”。连接器容器铺满各自阶段空隙并水平居中，箭头与标签均使用现有青蓝高亮主题色；不绘制卡片级 `Path`。
- 多对多关系只通过卡片内摘要表达：镜头卡显示“关联参考设定：待生成 / 无 / 名称列表”，参考设定卡显示“用于镜头：编号列表 / 未用于任何镜头”。参考设定名称编辑后，相关镜头摘要实时刷新。
- 卡片选择继续服务 Agent 当前上下文，并以选中描边和相关卡片轻量描边反馈关系；选择卡片、切换 Agent 焦点、滚动或缩放都不会生成或改变阶段箭头。点击画布空白或按 `Esc` 仍可清除 Agent 目标。
- 画布支持 20%–200% 缩放并以指针位置为中心：画布非滚动编辑区可直接滚轮缩放，`Ctrl`+滚轮可在任意区域缩放；中键或 `Space`+左键可拖动画布。右下角固定 HUD 提供缩小、当前比例、放大、适应全部及快捷键提示，HUD 不随画布内容移动。
- 工作台画布以低对比点阵提供空间参照：点阵锚定画布世界坐标，平移时相位随内容移动、缩放时点距随 `ZoomFactor` 改变；四边渐隐固定在当前可见画布视口，只淡化点阵，不淡化卡片、分组框、阶段连接器、HUD 或画布外 Agent 面板。
- 剧本、参考设定、分镜和段落拆分各自使用统一的 16 DIP 虚线框对所属卡片区分组；阶段标题、状态、重新编辑/确认按钮和连接器均位于框外。参考设定合法 0 项完成态仍显示在参考设定卡片框内，长列表由外层画布滚动承载，不增加阶段内部滚动。
- 右侧 Agent 面板位于画布缩放和平移区域之外，唯一切换按钮固定在工作台顶栏最右侧；真实项目标题为“项目名 Agent”，临时工作台为“工作台 Agent”。展开态按钮向右表示收起，折叠态按钮向左表示展开，动作名和 Tooltip 与图标语义一致。`Brief` 阶段每次进入时默认收起；用户手动展开后，可见工作区不小于 640 DIP 时采用安全停靠并排，低于 1000 DIP 时面板宽度最多为 360 DIP，同时初始 Composer 切换为紧凑页脚；低于 640 DIP 时才使用覆盖式面板。`ScriptDraft` 及后续阶段保留原行为：宽窗口以 384 DIP 停靠，小于 1000 DIP 时以最大 360 DIP 覆盖；收起时面板设为 `Collapsed`、布局列宽与间距归零，返回宽布局时恢复用户此前的宽屏偏好。窄窗口仍保持相同的左到右画布拓扑，通过缩放、平移和水平/垂直滚动访问后续阶段。
- 每张参考设定最多保存 8 张图片，单张最大 15 MiB，支持 `.png`、`.jpg`、`.jpeg`。
- 导入时校验扩展名、PNG/JPEG 文件头、大小和数量；应用将文件复制到项目目录，不依赖原始外部路径。
- 参考设定卡宽度为 760 DIP：文字字段位于左侧，独立图片区位于右侧，避免图片把卡片纵向撑高。图片使用 `Uniform` 完整适配而不裁切；图片区既支持“添加图片”选择器，也支持拖入 PNG/JPEG，任一文件无效时整批不导入。每张缩略图代表一张独立参考图片；单击后打开只展示该图的页内单实例模态覆盖层，不提供轮播或张数导航。覆盖层面板的宽、高分别以当前 `XamlRoot`/工作台可用区的 80% 为上限，并按图片固有宽高比计算实际尺寸；主窗口缩放只重算同一面板，不创建第二份预览视觉。预览支持通过系统保存选择器把项目内原文件下载到用户指定位置；下载不转码、不修改项目或 `WorkspaceRevision`。
- 四个“选择整个阶段”按钮均以一次 `Click`、UI Automation Invoke、`Enter` 或 `Space` 选择对应 Agent 阶段上下文；按钮点击不会继续被画布空白点击逻辑清除，点击真实画布空白或按 `Esc` 仍可取消选择。
- 图片存储路径固定为：

```text
<ProjectRoot>\<ProjectId:N>\references\<ReferenceAssetId:N>\<ImageId:N>.<ext>
```

- `project.json` 只保存安全相对路径、稳定图片 Guid、原始文件名和大小；工作区 DTO 读取时得到项目内绝对路径。
- 图片预览异步解码并通过 OneWay 绑定刷新；移除图片先持久化元数据，再 best-effort 删除本地副本。
- 重新编辑剧本成功落盘后，best-effort 清理该项目的 `references` 目录；重新编辑参考设定保留现有图片。阶段级参考设定提案沿用稳定资产 Id 保留同资产图片，只在成功落盘后 best-effort 清理已删除资产的图片。

### 3.4 可逆链路

```text
SegmentDraft
├─ 重新编辑分镜 → ShotDraft，保留剧本、参考设定、图片、分镜和项目上限，清除全部段落
├─ 重新编辑参考设定 → ReferenceAssetsDraft，保留剧本、参考设定、图片和项目上限，清除分镜、关联与段落
└─ 重新编辑剧本 → ScriptDraft，保留剧本和项目上限，清除参考设定、分镜、段落与附件

ShotDraft
├─ 重新编辑参考设定 → ReferenceAssetsDraft，保留剧本、参考设定、图片和项目上限，清除分镜和全部关联
└─ 重新编辑剧本 → ScriptDraft，保留剧本和项目上限，清除参考设定、分镜与附件

ReferenceAssetsDraft
└─ 重新编辑剧本 → ScriptDraft，保留剧本，清除参考设定与附件
```

- 回退对话框默认取消，明确提示被清除的范围和本地图片副本。
- 用户取消时不调用服务、不写盘、不调用模型。
- 用户确认后在项目锁内验证 `ExpectedStage`、构造候选状态并原子写盘；只有落盘成功后 UI 才切换。
- 回退命令本身不调用模型。重新确认剧本只生成参考设定；重新确认参考设定才生成分镜；确认分镜并填写项目上限后才生成段落，保留三个人工检查点。

### 3.5 项目持久化与兼容性

- 当前项目格式为 schema v6。每个项目独占 `<ProjectRoot>\<ProjectId:N>\project.json`，上一份有效主文件通过正常原子替换保存在 `project.json.bak`。
- Packaged 使用 `ApplicationData.Current.LocalFolder\Project`。Unpackaged 优先使用 `AppContext.BaseDirectory\Project`；该目录不可写且没有需要保护的既有数据时，回退到 `%LOCALAPPDATA%\AIPromptManager\Project`。
- 临时文件与目标同目录；完整写入、`Flush(true)` 后使用 `File.Replace` 或 `File.Move` 原子提交。
- schema v1–v5 使用各自只读兼容类型完成结构校验，再映射为当前内存状态；v4、v5 数字阶段均由独立旧枚举显式解码，不能直接按 v6 枚举反序列化。仅打开旧项目不会改写文件，第一次后续成功保存才写入 v6，并由正常替换流程把旧主文件保留为 `.bak`。
- v5→v6 保持原 0–3 阶段，项目视频上限默认为空、段落为空且分镜未冻结；v1–v4 沿用原迁移语义后补齐相同默认值。v1/v2 的旧逐镜头图片提示词只参与旧格式完整性校验，不进入当前 v6 DTO、工作台 UI、Agent 输入或后续 v6 写回。
- 新项目首次持久化的 `WorkspaceRevision` 为 1，v1–v3 映射为 0；只有剧本、镜头、参考设定、阶段或附件等实际工作台内容变化才递增。聊天写入和内容相同的自动保存不得递增。
- 未知未来 schema、重复或无法确认的版本字段不会读取旧备份覆盖，也不会自动降级写回。
- 主备份均不可用、存储不可访问或既有安装目录数据不可写时返回明确错误，不伪装为空列表或成功。
- 删除项目递归删除精确 Guid 目录；权限或 I/O 错误不会被折叠为 `NotFound`。

### 3.6 统一应用数据存储与迁移

- 用户选择的是父目录；实际自定义应用数据根固定为 `<SelectedParent>\AIPromptManager`，不会允许用户另行指定应用根名称。
- 自定义根目录结构固定为：

```text
<AIPromptManager>\
├─ storage-manifest.v1.json
├─ Project\
└─ Providers\
   ├─ provider-settings.v1.dat
   └─ provider-settings.v1.dat.bak
```

- `Project` 保留完整项目 JSON、备份和项目内参考图片附件；`Providers` 保存供应商设置主文件与备份。供应商文档仍由 Windows DPAPI CurrentUser 整体加密，迁移时复制原 ciphertext，不解密后重新落盘。
- 未启用自定义位置时继续使用现有平台默认路径：项目和供应商路径分别以各自解析结果为权威源；`ActiveDataRootPath` 为空，`IsCustomLocation` 为 `false`，不得把两个默认位置虚构成一个统一根目录。
- 固定控制文件 `%LOCALAPPDATA%\AIPromptManager\storage-bootstrap.v1.json` 及其备份只保存 schema、active、pending、迁移 ID、待继承标记和安全错误码，不保存项目内容、供应商配置或 API Key。
- 选择新位置只完成路径、写入能力、目标占用和物理重叠校验，然后原子记录 pending；当前进程不复制数据、不切换 Store，并继续使用旧位置。目标不存在时下次启动复制数据；目标已存在时只有通过清单、固定结构、项目只读校验和 DPAPI 供应商配置校验的既有 AIPromptManager 根才会标记为可继承。失败的 pending 可以由新的位置选择替换。
- 应用下次启动时先取得进程生命周期独占租约，再解析或访问项目与供应商数据；迁移在创建 Project Store、Provider Store 和模型服务之前完成，第二实例不能访问或探测这些数据路径。
- 迁移在目标同级创建当前 migration ID 专属的 staging 目录，复制项目和供应商主备文件，逐文件核对长度与 SHA-256，并分别执行 `ProjectJsonStore` 和 DPAPI Provider Store 的只读语义校验。全部通过后才以同父目录 rename 启用 final target，再原子提交 active bootstrap。
- 源目录始终保留。目标已存在时不合并、不覆盖；兼容的既有根只执行继承（不复制、不覆盖），并在重启后直接成为 active 根；不兼容目标仍返回冲突。只有 migration ID、词法目标、物理目标和目录身份均匹配的 owned final 才能作为普通复制迁移的崩溃恢复结果继续校验。
- 自动清理只允许删除由 target 与 migration ID 内部派生、marker 和目录身份均匹配且不含 reparse point 的精确 staging sibling；final target 即使 bootstrap 提交失败也不得自动删除。
- 迁移、校验或 bootstrap 提交失败时继续使用旧 active 路径并保留 pending 与 migration ID，供下次启动重试；无法证明 bootstrap 主备状态时进入 `Unavailable`，不得猜测位置。
- 自定义 active 根、`Project` 或 `Providers` 当前不可访问、不可写、物理层级不一致或包含不安全的 reparse ancestor 时，应用进入 `Unavailable`，不得静默回退默认目录。

### 3.7 LLM 供应商设置

- 内置 16 个常见供应商预设和 3 个自定义兼容预设，共 19 项；不硬编码模型 ID。
- 用户可配置显示名称、启用/默认状态、Base URL、鉴权、API Key、自定义 Header、超时、重试和多个结构化模型；新建供应商的请求超时默认为 120 秒，合法范围保持 5–600 秒，已保存配置继续使用用户原值。
- 模型可配置 `ModelId`、显示名称、上下文窗口、最大输出、推理能力、默认思考开关和思考强度。
- API Key 不通过公开 DTO 回读；编辑时留空为保留、输入为替换，显式操作才会移除。
- 设置作为 DPAPI 加密的完整 JSON 文档原子保存并保留备份；公开状态只暴露 `HasApiKey`。
- 保存配置本身不发起连接测试；用户只能对已保存且无未提交修改的供应商显式验证。供应商只有一个模型时直接开始；多个模型时先显示模型数量、调用成本提示和默认“取消”的确认，再允许开始批量验证。
- 一次供应商验证按保存顺序串行验证其全部模型，每个模型只发送一次极小真实推理请求；不重试、不回退、不做模型发现或流式输出。单个远程失败不阻止后续模型；用户取消、配置变化或供应商删除会停止批次，且不提交半批次验证结果。完整批次结束后只原子持久化一次结果。
- 连接测试覆盖 `OpenAICompatible`、`AnthropicMessages`、`GeminiNative`、`AzureOpenAI` 和 `OllamaNative` 五类协议，按协议构造端点、鉴权、请求体及成功响应校验。连接成功但工作台尚未支持消费该协议时显示“连接可用 · 工作台暂不支持”；当前只有 `OpenAICompatible` 可供工作台使用。
- 设置中的默认供应商、默认模型和模型默认思考行为仍是新工作台的初始化权威；工作台选择器只列出已启用的 `OpenAICompatible` 模型，`Effort` 模型可选“默认、低、中、高、极高”，其他能力只允许“默认”。“默认”保留所选模型已保存的默认思考开关与强度。
- 每个工作台首次加载时读取一次供应商快照，随后在该 View 的进程生命周期内保留自己的临时选择；返回项目中心再进入同一缓存工作台不会重置。工作台选择不调用供应商保存接口，也不写入项目 DTO、`project.json`、Agent turn 或任何存储 schema。
- 剧本、分镜、参考设定生成和三类 Agent 单卡修订均在操作开始时捕获不可变的 `ProviderId + ModelId + WorkbenchReasoningMode` 快照；非空快照按 ordinal 模型 ID 精确解析且不回退全局默认，连接验证状态不作为实际发送门禁。未选择执行模型时模型请求入口保持禁用。
- 底部 `Home.Status.Model` 在工作台内实时显示当前实际供应商、模型 ID、思考强度和该模型自己的验证语义，返回项目中心恢复设置默认状态。工作台模型选择器同步显示每个已配置模型的独立验证结果，不再用默认模型结果替代其他模型。
- 供应商聚合状态为：全部模型成功显示绿色，部分成功显示琥珀色；未验证、全部失败、批次不完整或存在未保存修改时显示中性灰色。模型明细分别显示成功、失败或尚未验证；原 `276 + 16 + *` 两列供应商/编辑器布局及默认模型、默认思考控件不变。
- schema v3 持久化聚合及逐模型的时间、延迟、稳定结果码、工作台支持状态和配置指纹；关键连接参数或模型集合变化后旧结果立即失效。v2 迁移只允许当时的默认模型继承仍有效的旧结果，其余模型保持未验证；v1 全部从未验证开始。公开状态和日志不回显 API Key、请求正文或原始响应。

### 3.8 项目 Agent 会话与提案

- 每个真实项目在 schema v5 中持久化独立的 Agent turn 历史；临时工作台在创建真实项目前不发送 Agent 请求。历史在应用重启后恢复，并保留单卡或阶段目标类型、稳定目标键和当时的显示名称快照。
- 同一项目同一时间最多存在一个 `Requesting` 或 `ProposalReady` turn。有效请求按 `ProjectId + RequestId` 幂等；活动请求的命令指纹包含目标、标签快照、指令和预期修订号。
- 结构化候选 DTO、模型原始响应、API Key 和供应商密钥不写入项目文件。候选只保存在应用进程内，30 分钟后过期；应用重启后仍可查看历史，但未应用候选不可恢复为可应用状态。
- Prepare 先持久化 `Requesting`，释放项目锁执行模型请求，再按结果持久化 `ProposalReady` 或失败状态。Apply 必须同时核对候选存在、TTL、目标身份和 `WorkspaceRevision`；成功后把目标内容、修订号和 `Applied` turn 一次原子写入。Discard 只写会话状态。
- 重新编辑剧本会把 ReferenceAsset、Shot 及对应阶段历史标记为上游失效；重新编辑参考设定会把 Shot 与 ShotStage 历史标记为上游失效。两种回退都会令全部活动提案失效，但保留可读历史。
- 启动时将残留 `Requesting` 映射为“请求已中断”，将没有内存候选的 `ProposalReady` 映射为“已过期”；读取本身不立即改写项目文件。
- 已确认的剧本或参考设定进入下游阶段后仍可被选择为 Agent 上下文，但属于 `Locked`：右侧输入框和发送按钮禁用，面板主动说明锁定原因、回退影响并提供对应的“重新编辑剧本”或“重新编辑参考设定”入口，不再让用户先发送请求后才得到含糊的卡片变化错误。最终 `ShotDraft` 的镜头仍可直接编辑和作为 Agent 目标。
- Agent 面板中的重新编辑入口复用原确认框且默认取消。取消不调用工作区服务、不写盘、不改变修订号、阶段、选择或未发送文字；确认重新编辑剧本时保留剧本并清除参考设定、分镜及其本地图片副本，确认重新编辑参考设定时保留剧本、参考设定及图片并清除分镜和关联。仍然存在的选中卡片和未发送文字继续保留，操作不会自动发送 Agent 请求，成功后焦点回到 Agent 输入框。
- Agent 请求准备时先判断目标是否真实存在：目标不存在返回 `InvalidAgentTarget`；目标存在但因阶段或冻结状态不可修订时返回 `UpstreamFrozen`。`WorkspaceChanged` 仍只表示乐观修订号冲突，三类错误不互相冒充。

### 3.9 界面视觉语言

- 应用自有界面采用统一的语义圆角层级：`Surface = 16`、`Card = 12`、`Inset = 10`、`Control = 8`、`Compact = 6`、`Pill = 999`。主面板、内容卡、嵌套表面、普通控件和紧凑控件各自只使用对应层级，不按页面临时选择数值。
- 状态胶囊等明确的 pill 形状使用 `AppCornerRadiusPill`；窗口边框、系统菜单、系统选择器及 WinUI 原生控件内部形状继续遵循操作系统样式，不强行覆盖。
- 固定深色界面保持低对比层级、克制描边和青蓝交互强调；减少无意义的圆角容器嵌套，优先用留白、标题与分隔线表达二级层级。
- 用户主动触发的页面和面板切换采用轻量的透明度与位移动效：快速 83ms、标准 167ms、强调 250ms，位移按卡片 4 DIP、页面 8 DIP、面板 24 DIP 分级；系统关闭动画时立即落到最终语义状态。
- 主窗口左侧导航、工作台顶栏和底部状态栏统一使用 `RailBrush` 作为应用框架层；主内容继续使用 `ShellBrush`，不再把 Raised Card 表面扩张为全局导航背景。
- 底部状态栏中央保留唯一的非阻塞应用提示槽 `Home.Status.Notice`：仅呈现当前活动工作台的参考图片拖入、导入和拖出状态，并按 `Accent / Success / Warning / Error / Neutral` 语义着色；文本保持单行截断，完整内容通过 Tooltip 与 UI Automation 暴露。离开工作台时清空，缓存的非活动工作台事件不得覆盖当前提示。需要用户处理的工作台错误继续由现有 `FeedbackInfoBar` 独占，不在底栏重复；该提示槽不保存历史、不排队，也不使用自动消失计时器。
- `Brief` 阶段采用页面级初始创作层级：阶段标签、标题与说明直接位于页面内容区，下方只有一个 `Surface = 16` 的对话 Composer，不再套大尺寸外层 Card。默认 Agent 收起时，整组内容以 `WorkbenchContentHost` 主内容列为基准水平、垂直居中，内部文字保持左对齐；Agent 停靠展开时改以剩余主列居中，短窗口仍通过滚动访问输入和发送按钮。
- `Brief` 阶段的 Agent 默认收起；用户手动展开后只显示“项目名 Agent”标题、模型服务状态和简短引导，隐藏当前上下文、项目历史、Agent 输入区和提案区。进入 `ScriptDraft` 及后续阶段后恢复现有完整 Agent 功能。
- Agent 面板的模型服务“尚未验证 / 未配置 / 配置不可用”和锁定目标引导使用统一的深琥珀提醒面、1 DIP 警示描边与明确文字；正常请求和完成状态继续使用中性表面，模型请求失败仍由红色错误 `InfoBar` 表达，不能只靠颜色区分状态。

### 3.10 参考图片双向拖放

- 系统 Picker 与拖入统一保留 `StorageFile` 授予的访问能力，通过 `IReferenceImageImportSource.OpenReadAsync` 打开只读流；不得读取、保存或回退依赖 `StorageFile.Path`。因此本地文件、云盘占位文件、虚拟文件及 broker 授权文件只要系统仍允许打开流，就使用同一导入链路。
- 单批最多接收 8 个输入，每张仅允许 PNG/JPG/JPEG、非空且不超过 15 MiB，并校验真实 PNG/JPEG 文件头。批次采用严格全有或全无语义：任一输入不是文件、扩展名不受支持、内容伪装、读取失败、取消或超过限制时，不导入该批次中的任何图片，也不修改项目 JSON 或 `WorkspaceRevision`。
- 导入期间按完整内容 SHA-256 去重。与当前参考设定已有图片或同一批次内图片字节完全一致时自动跳过并报告数量，不占用 8 张上限；同名但内容不同的图片允许并存。全部输入均为重复时返回成功摘要，但不写盘、不递增修订号。
- canonical 参考设定缩略图和段落卡展开区中的每张真实缩略图都可单张拖出；拖动源按 WinUI XAML 官方模式直接设置在显示内容的 `Image` 上，由 `CanDrag`、`DragStarting` 和 `DropCompleted` 构造文件 `DataPackage`。拖动图片不再嵌套于 `Button` 内容树，避免 `ButtonBase` 的按压/Click 处理抢占原生拖动手势；鼠标单击图片仍通过 `Tapped` 预览或切换当前图片，旁侧独立小按钮保留键盘和辅助技术入口。文件通过 `DataPackage.SetStorageItems` 交给 Shell，并使用系统默认拖动视觉，不依赖可选的 `DragUI.SetContentFromDataPackage`。拖出固定为 `Copy`，删除按钮与预览“下载…”入口保持原语义。
- 外部 Shell 只接收由 `IReferenceImageDragExportService` 创建的临时普通文件，绝不接收项目附件原路径。临时副本先写入 `.partial`，校验长度并刷新后再提交；拖动完成后保留 10 分钟供 Shell 读取，取消或失败立即 best-effort 清理，超过 24 小时的 owned lease 可由安全 sweep 回收。拖出、完成回报与清理均不修改项目内容或修订号。
- 临时清理只处理精确临时根下、具有有效 owner marker、稳定 Guid lease 且不包含 reparse point 的目录；无法证明归属时 fail closed。该功能不新增清单能力、NuGet、持久化 schema 或外部服务。

## 4. 主要实现边界

- `Application/Projects/ProjectContracts.cs`
  - 定义项目 DTO、普通创建与脚本创建命令、错误语义及 `IProjectService`。
- `Application/Projects/PersistentProjectService.cs`
  - 实现项目中心普通创建、按脚本创建、列表、大小写无关重名校验和目录级删除。
- `Infrastructure/ProjectPersistence/ProjectStorageModels.cs` / `ProjectJsonStore.cs`
  - 实现 schema v6、v1/v2/v3/v4/v5 独立只读兼容、原子 JSON、备份、持久 Agent turn、参考图片元数据、项目内附件与段落拆分数据存储。
- `Infrastructure/ApplicationStorage/ApplicationStorageContracts.cs`
  - 定义统一存储快照、Stage 命令、状态、稳定错误码和 `IApplicationStorageService`。
- `Infrastructure/ApplicationStorage/ApplicationStorageService.cs`
  - 管理固定 bootstrap、进程生命周期独占租约、默认/自定义 Store 路由、pending Stage、启动迁移提交、失败权威回读和 custom active 无回退状态。
- `Infrastructure/ApplicationStorage/ApplicationStorageMigration.cs` / `WindowsStoragePath.cs`
  - 实现同级 staging、复制与 SHA-256 校验、既有兼容根继承、只读业务解析、owned final 崩溃恢复、精确 staging 清理，以及祖先 reparse 拒绝、最终物理路径、目录身份和排他创建。
- `Application/Workbench/Contracts/ProjectWorkspaceContracts.cs` / `ProjectAgentContracts.cs` 与 `Application/Workbench/ProjectWorkspaceValidation.cs`
  - 定义四阶段状态、`WorkspaceRevision`、Agent 目标/turn/提案与 Prepare/Apply/Discard 接口、流式图片导入源、导入摘要、临时拖出 lease、附件命令、回退命令和全部业务校验。
- `Application/Workbench/Services/InMemoryProjectWorkspaceService.cs` / `.AgentConversation.cs`
  - 名称保留兼容性，实际以共享 `ProjectJsonStore` 为磁盘权威源；按项目串行化草稿保存、内容生成、确定性段落拆分、流式图片整批导入/去重/移除、阶段回退和会话写入，并在进程内管理有 TTL 的候选提案；Agent 目标准备明确区分真实目标缺失与已存在目标被上游阶段锁定。
- `Application/Workbench/ReferenceImageDragExportService.cs`
  - 按稳定项目/参考设定/图片 Id 重新定位附件，创建 Copy-only 临时导出 lease，并负责完成回报、宽限期和安全过期清理；不向 UI 暴露项目附件作为拖出文件。
- `Application/Agents/OpenAiCompatibleProjectAgent.cs`
  - 生成脚本、去重后的参考图设定，再基于剧本与参考设定联合生成分镜和使用映射；段落时间结构由本地确定性分段器固定，Agent 只补充段落生成描述和镜头风格提示词。单卡或完整阶段修订只返回候选内容，结构化响应必须通过严格解析与业务校验，不能直接落盘目标修改。
- `Presentation/Workbench/ProjectWorkbenchViewModel.cs`
  - 映射临时剧本、真实项目、逐镜头卡片、canonical 参考设定、逐段落卡片、单卡/阶段互斥选择、Agent turn/完整提案预览、项目化 Agent 面板标题、`WorkspaceRevision`、附件预览、忙碌状态、自动保存和安全错误；统一计算 Agent 目标的 `Unavailable / Eligible / Locked` 状态，并在阶段回退后刷新会话和提案状态。
- `Presentation/Workbench/ProjectWorkbenchView.xaml` / `.xaml.cs`
  - 呈现固定横向剧本/参考设定/分镜/段落拆分画布、三个水平居中的固定阶段连接器、逐参考设定/逐镜头/逐段落完整卡片、卡内多对多关联摘要、世界坐标点阵及视口边缘渐隐、四阶段卡片区虚线分组、缩放/平移 HUD、首次仅按横向宽度适配和固定选择描边。参考设定卡使用左侧文字、右侧媒体区，提供无裁切缩略图、基于 `StorageFile` 流的严格整批拖入、canonical 与段落缩略图的 Copy-only 单图拖出，以及按图片比例和当前工作台两轴 80% 上限重排的单实例模态覆盖层；段落卡显示只读时间、镜头切片和 canonical 参考设定，并开放生成描述、画面段落和镜头风格提示词三个文本字段；画面段落通过 `VisualDescription` 独立持久化。Agent 面板提供单卡或阶段完整候选、字段差异和增删摘要。该视图同时负责 `Brief` 页面级初始 Composer、以主内容视口为基准的水平/垂直居中、Agent 默认收起与精简内容、安全停靠并排、紧凑页脚和短窗口滚动兜底，以及支持快速反向动效且收起后完全退出布局的项目化 Agent 面板。`ScriptDraft` 及后续阶段还呈现锁定目标的原因、回退影响、琥珀警示面和可键盘访问的对应重新编辑入口。卡片在 `Loaded` 时登记稳定身份并清理同元素旧映射，`Unloaded` 时只按托管引用幂等移除，不再读取已脱树元素的 `DataContext`。
- `Presentation/Shared/AppMotion.cs`
  - 提供统一的 83/167/250ms 淡入位移、取消与快速反向语义，遵循系统 `AnimationsEnabled`；只接管自己创建的位移变换，并把 WinUI 默认单位矩阵视为无业务变换。
- `Presentation/Shell/MainWindow.xaml` / `.xaml.cs`
  - 保留项目中心全部能力；增加固定“工作台”项、临时工作台缓存、临时剧本转为真实项目的回调、项目中心/工作台内容切换动效，以及四段底部状态的呈现和模型设置入口。
- `Presentation/Shell/MainWindowViewModel.cs`
  - 维护项目集合、搜索、排序、计数、普通创建和删除，并汇总默认供应商/模型/验证状态、真实模型请求活动、项目数量和统一存储状态。
- `Presentation/Shell/SettingsWindow*`、`Presentation/Settings/SettingsView*` 与 `SettingsViewModel.cs`
  - 负责带分类导航和切换动效的独立设置窗口、统一存储位置的选择/确认/重启状态、供应商空态与编辑器、显式连接测试及验证结果呈现，以及对 Storage 和 Provider 应用服务的 UI 编排；不直接读写 bootstrap、项目 JSON 或供应商密文。
- `Application/Providers/**` 与 `Infrastructure/Providers/**`
  - 负责供应商配置、CurrentUser DPAPI 主备存储、只读迁移校验、五类协议的一次性连接探测，以及当前 OpenAI-compatible 工作台运行时。
- `App.xaml.cs`
  - 启动时先初始化统一存储并持有应用实例租约；只有租约有效且存储路由确定后才创建项目服务、供应商服务、模型客户端和工作区服务。窗口关闭时释放模型客户端与存储租约。

业务层不依赖 WinUI；View 和 ViewModel 不直接访问 JSON 文件或供应商存储实现。当前没有 Web 服务、数据库或平行源码树。

## 5. 当前验证状态

### 已验证

- 参考图片双向拖放集成已显式执行 `Debug x64` 构建，产物位于 `bin\x64\Debug\net8.0-windows10.0.19041.0`，结果为 0 错误、0 警告。静态审查确认 Picker 与 Drop 不再读取 `StorageFile.Path`；整批输入先完成流式读取、大小/文件头校验和 SHA-256 去重后再一次提交；拖出只发布临时副本且固定为 Copy。用户真实鼠标复验发现旧缩略图 `Button` 无法开始拖出；现已把实际 `Image` 从 `Button` 内容树中拆出，增加稳定 `Tag` 源解析，并移除不参与文件传输、可能单独失败的 `DragUI.SetContentFromDataPackage` 装饰调用。此次未执行 ARM 构建，也未修改持久化 schema、应用清单或依赖；Explorer/桌面的真实鼠标拖出仍由用户在目标电脑验收。
- 已通过 `vs_mcp_calvin` 核对正确解决方案为 `AIPromptManager.slnx`、启动项目为 `AIPromptManager.csproj`；完成 Brief 初始 Composer、分阶段 Agent 呈现及主内容视口居中修订后，VS 构建状态为 Done、失败项目数为 0，Error List 为 0 错误、0 警告。另显式执行 Debug x64 构建，结果为 0 错误、0 警告，并确认 x64 XBF 与 DLL 已刷新。
- 所有打开文档均已保存，调试状态为 Design；本轮 QA 只启动并精确清理正确的 Debug x64 AppX 进程，最终 `AIPromptManager` 进程数为 0。`Nikki` 与 `Nikki2` 的主文件及备份在 QA 前后哈希、长度和时间戳均未变化。
- 项目中心仍保留 `Home.Projects.Create`，固定“工作台”入口为独立的 `Home.Workbench.Open`；无当前项目时工作台只显示手工剧本卡，确认后按标题创建真实项目并拆分分镜。
- 用户现有 schema v3 项目 `Nikki` 在运行时加载为 8 张独立镜头卡、6 张唯一 canonical 参考设定卡和 42 条持久多对多数据关系；旧 Lane 同步引用卡运行时数量为 0。镜头 01 关联 5 张参考设定，参考设定 01 被镜头 01–08 共享，每份参考设定只呈现一次。
- 两个固定阶段连接器不生成卡片级动态连线，旧 Relationship/Connection 类 AutomationId 和 `Workbench.Relationships.Status` 数量均为 0；每个连接器容器铺满对应 152 DIP 空隙，内部箭头由布局精确水平居中。
- 1770×1140@144 DPI、100% 缩放、水平偏移 0 的 packaged x64 进程已通过 UI Automation 与 PrintWindow 检查：40px SemiBold 青蓝箭头及 12px 青蓝标签清晰可见，第一阶段箭头在剧本和分镜之间左右留白对称。
- 折叠态 `Workbench.Agent.Toggle` 的动作为“展开 Agent 面板”，实际显示向左图标；展开态标题与面板 UIA 名称显示 `Nikki Agent`，按钮动作变为“折叠 Agent 面板”且实际显示向右图标；再次切换状态正常。
- 1050×900@144 DPI 覆盖式布局已检查：箭头仍在阶段空隙中心且未变暗，折叠态向左、展开态向右，`Nikki Agent` 标题和面板内容完整位于窗口内。
- 临时工作台标题静态契约为 `工作台 Agent`；`PromoteScratch` 在真实项目创建成功后通知 `AgentPanelTitle`，标题立即切换为“项目名 Agent”。
- 卡片字段和稳定 AutomationId 仍存在；完成态上游卡片按回退契约只读，当前参考设定字段可直接编辑。旧卡片内 Revision/Agent 输入控件数量为 0，唯一 Agent 编辑框位于固定右侧面板。
- Agent 修订静态契约和构建已核对：`PrepareRevisionAsync` 只生成候选，`ApplyRevisionAsync` 通过目标与 `ExpectedWorkspaceRevision` 校验后才写工作台，`DiscardRevisionAsync` 不改工作台；公开旧直接 `Revise*` 路径已移除。
- schema v5 已包含 `WorkspaceRevision`、持久 Agent turn、单卡/阶段目标和预期修订号；候选正文、原始模型响应、Base URL 与 API Key 不写入项目文件。v1/v2/v3/v4 独立只读兼容映射和首次后续保存升级到 v5 的代码路径已静态核对并通过编译。
- 参考图片异步预览与添加/移除入口保留；用户已手动确认系统选择器和实际添加路径正常。“移除参考图”“重新编辑剧本”“重新编辑参考设定”三个确认框的取消路径均保留原卡片。
- 阶段箭头与 Agent 标题方向修订截图位于 `obj/qa-artifacts/agent-arrow-title-toggle-20260730/`，覆盖宽窗折叠/展开与 1050 窄窗折叠/展开四个状态。
- 本轮 1A 布局通过 UI Automation 验证：`Workbench.Agent.Toggle` 始终且仅有 1 个；宽窗收起后 Agent 面板从 UIA 树消失，画布 `ScrollPattern.HorizontalViewSize` 由展开态 57.35% 增至收起态 81.93%，证明停靠列被回收；窄窗收起/展开均为 50.36%，展开面板宽约 539px（144 DPI 下约 360 DIP）且只覆盖、不重排画布。
- 同步后的 packaged x64 最终冒烟通过：打开 `Nikki` 后依次得到“展开 Agent 面板 → 折叠 Agent 面板 → 展开 Agent 面板 → 折叠 Agent 面板”，展开状态的 UIA 面板名为 `Nikki Agent 面板，尚未验证，尚未选择卡片`。
- 本轮 1A 视觉语言已迁移为 `Surface/Card/Inset/Control/Compact/Pill = 16/12/10/8/6/999` 六档语义资源；项目中心、设置窗口、供应商编辑器、工作台卡片、HUD、Agent 面板、NavigationViewItem、ListViewItem、InfoBar、Expander 和对话框均使用对应层级，旧 `Large/Medium/Small` 资源已无源码引用。
- 本轮 2A 首次视口已实机验证：1180×760 DIP 窗口打开 `Nikki` 后缩放为 57%，剧本、分镜和参考设定三阶段同时进入横向视口；计算只读取内容宽度，不受纵向长列影响。恢复按钮最终回到 100% 并把横向、纵向偏移归零。
- 设置独立窗口已通过 UI Automation 与 PrintWindow 检查：六个分类、供应商列表、空态、添加供应商预设步骤和完整 DeepSeek 表单均可达；五个静态分类页使用“viewport 拉伸外层 + 960 DIP 上限内层”保持对称留白。1280×800 DIP 和 700×650 DIP 下均未见文字裁切、右侧圆角丢失或布局越界；30ms 快速切换“通用 → 隐私与安全”后只保留最终页面。
- 工作台 Agent 面板在 1180×760 DIP 停靠/覆盖边界及 900×760 DIP 窄窗覆盖态均已检查；30ms 快速“收起 → 展开”最终保留 `Nikki Agent` 可见面板，随后正常收起并从 UIA 树消失，按钮动作名与最终状态一致。
- 项目中心、设置页和工作台的新截图证据位于 `obj/qa-artifacts/apple-motion-20260731/`；旧圆角与输入控件证据仍位于 `obj/qa-artifacts/sidebar-radius-20260730/`、`sidebar-radius-inputs-20260730/` 和 `sidebar-radius-final-20260730/`。
- 本轮桌面 QA 前后用户项目 `Nikki` 与 `Nikki2` 的 `project.json` SHA-256 均保持不变：`4F12E14D273C21062840B55EFB98EA9F9B60DE0A5A29630A0C5F21368B229A96` 与 `2C8FC40B1C2A9E32A0FD6D8F1943E8E86AD1B89EE8D787C2D56D16A20375C2E5`。
- QA 对用户提供的 2421×1302 截图完成像素量化：默认 Agent 收起时，Composer 相对主内容区水平向右偏 72px、垂直向上偏 172px，整组内容水平向右偏 72px、垂直向上偏 238px；确认这是实际几何缺陷，不是文字对齐或隐藏 Agent 占位造成的视觉错觉。
- 居中修订在初始 ScrollViewer 内增加铺满视口的无视觉 Grid，明确 Stretch 内容对齐，将 `InitialComposerContent` 改为垂直居中，并把宽屏、常规和紧凑状态的上下 Margin 改为对称值；绑定、AutomationId、快捷键、文字左对齐和业务入口保持不变。Debug x64 构建为 0 错误、0 警告，x64 XBF/DLL 已刷新。
- 修复后的独立桌面 QA 已确认正确解决方案、启动项目、x64 运行产物、构建、数据保护与进程清理；受限桌面会话无法取得应用窗口句柄，因此 UI Automation 与 PrintWindow 未能执行，不得声明修复后的几何居中、Agent 展开态或短窗口滚动已通过运行态验收。基线截图证据位于 `obj/qa-artifacts/brief-center-geometry/`。
- 锁定 Agent 目标修订已通过静态契约核对和两次构建：VS 解决方案构建状态为 Done、失败项目数为 0，Error List 为 0 错误、0 警告；显式 Debug x64 构建同样为 0 错误、0 警告。静态检查确认锁定剧本/分镜仍可保留为上下文但不能发送，两个 CTA 使用稳定 AutomationId 并复用默认取消的现有确认框；确认路径调用原阶段回退服务、刷新会话且不自动发送，真实目标缺失与阶段锁定分别映射为 `InvalidAgentTarget` 和 `UpstreamFrozen`。
- 本轮分别尝试隔离 self-contained x64 和已确认属于当前项目的 packaged x64 运行产物；两次进程均能启动但持续 `MainWindowHandle = 0`，UI Automation 顶层窗口数为 0，因而没有生成可接受的 PrintWindow 截图。两个测试进程均已按精确 PID 和可执行路径清理，最终 `AIPromptManager` 进程数为 0；该结果只证明本轮桌面会话未取得窗口，不代表锁定引导的运行态 UI 已通过或失败。
- x64 免安装发布配置已显式启用 `WindowsPackageType=None`、`WindowsAppSDKSelfContained=true`、`.NET self-contained` 并关闭 trimming。旧 `bin\win-x64\publish` 因缺少 `Microsoft.UI.Xaml.dll`，启动时在 `DeploymentManagerCS.AutoInitialize.AccessWindowsAppSDK()` 抛出 `REGDB_E_CLASSNOTREG (0x80040154)`；新 `bin\Release\net8.0-windows10.0.19041.0\win-x64\publish` 含 509 个文件、完整 WinUI/Windows App Runtime（约 262.66 MiB），精确发布 EXE 已取得标题“AI 提示词管理器”的真实 HWND 且进程可响应，随后按测试 PID 清理，近 5 分钟无新增 AIPromptManager Application Error/.NET Runtime 事件。
- 世界坐标点阵、卡片区虚线分组和 Agent 琥珀提示块已通过独立静态契约审查：点阵仅使用四个非交互 `Path` 几何层和 40ms 合并刷新，点距与相位分别由缩放和滚动偏移计算，边缘渐隐只依赖视口；三个虚线框不参与命中测试且不包含阶段标题、操作或连接器；服务提醒只映射 `ReadyUnverified / NotConfigured / ConfigurationUnavailable`，锁定提示保留现有 UIA ID 与 CTA。
- 同一快照经 `vs_mcp_calvin` 解决方案构建和显式 Debug x64 构建均通过：`Done`、`FailedProjects=0`、Error List 0 错误/0 警告，显式 x64 结果同样为 0 错误/0 警告。独立 QA 启动当前 Debug x64 AppX PID 43672 后约 51 秒仍无 HWND/UIA 顶层窗口，因此未生成或复用截图；进程已按精确 PID 清理，Nikki/Nikki2 主文件及备份哈希、长度和时间戳保持不变。
- “重新编辑分镜”批量重建卡片时的间歇 `COMException` 已修复：`WorkflowNode_Unloaded` 不再读取已脱树元素的 `DataContext`，改为按 `FrameworkElement` 托管引用在镜头/参考设定字典中幂等反查清理；两个 `Loaded` 注册器会先移除同元素旧键再登记稳定 `Sequence/Id`。独立 QA 对正常卸载、重复卸载、旧卡迟到卸载和同元素换键四种状态的静态演算均通过；VS 解决方案/项目构建与显式 Debug x64 构建均为 0 错误、0 警告。

- 统一应用存储的冻结候选已通过显式 Debug x64 构建，结果为 0 错误、0 警告；冻结 DLL SHA-256 为 `0106BCE2B6347148584E667C364F415CD82C4566C57448C60C69DF96B6CE820A`。
- 统一应用存储已完成只读静态安全审查，未发现 P0/P1 契约偏差。生产初始化在默认路径解析前取得进程生命周期租约；Stage 在写入探测前后验证 source、active、target 的目录身份、最终物理路径、重叠关系和目标占用；custom active 不可用时不回退；迁移 manifest 绑定词法/物理 target 与 128-bit/fallback 文件身份；staging 排他创建且自动删除入口只接受精确 staging。
- 全新隔离数据的核心运行矩阵为 8/8 通过：Stage 只记录 pending；下次启动完成项目主备、参考附件、供应商主备共 5 个文件的长度与 SHA-256 一致迁移；CurrentUser DPAPI 密文仍可解密；旧源保持不变；失败保留 pending 并可在下次启动重试；matching manifest 可恢复 rename 后 bootstrap 未提交的崩溃窗口；第二实例为 `Unavailable` 且不会探测项目目录。
- 附加安全矩阵的有效场景为 6/6 通过：`SUBST` 物理重叠被拒绝，dangling target/staging 不被覆盖或误删，owned staging 清理不触碰 foreign final，移除冲突后可重试成功。测试只使用 `C:\tmp` 下的全新 Guid 数据和假 API Key，未访问 LocalAppData、Nikki 或 Nikki2；约 256 MiB 的专用临时根已在精确路径校验后清理。
- 五类供应商连接探测与验证状态持久化已完成集成：每次模型验证最多一次 HTTP 请求且无重试；响应上限为 64 KiB；只允许 HTTPS 或 loopback HTTP；验证前后均核对配置指纹，测试期间配置变化时不写入过期结果。Anthropic、Gemini、Azure、Ollama 与 OpenAI-compatible 的端点和成功包络均有独立解析，内容阻断、鉴权、权限、限流、超时、网络、端点/模型不存在和服务不可用等结果使用稳定错误语义。本地假 HTTP 批量矩阵 5/5 通过：三模型全成功、部分失败均按保存顺序发出 3 次请求并仅提交一次聚合结果；用户取消和配置变化分别在 2 次、1 次请求后保持零提交；v2 默认模型迁移保持其他模型未验证。该矩阵未访问真实外部模型，也未改写用户供应商配置。
- 设置窗口运行态已通过 VS 调试上下文核对：已保存的 `DeepSeek / deepseek-v4-flash` 显示“配置 · 已保存”“连接 · 尚未验证”，验证卡片可见、测试按钮可用，模型、延迟、验证时间和说明字段均按未验证状态显示；`Settings.Provider.ConfigurationStatus`、`Settings.Provider.Verification.Status`、`Settings.Provider.Verification.Card` 与 `Settings.Provider.Verification.Test` 四个稳定 AutomationId 均存在。本轮未点击测试按钮，未发送真实外部模型请求，也未修改用户供应商配置。
- 主窗口底部状态栏运行态已通过 VS 调试上下文核对：默认模型显示 `DeepSeek / deepseek-v4-flash · 尚未验证`，请求状态为“模型请求空闲”，项目数为“2 个项目”，存储状态为“项目与供应商配置保存到自定义位置”；四个常驻状态项分别保留 `Home.Status.Model`、`Home.Status.Runtime`、`Home.Status.Projects`、`Home.Status.Storage`，中央按需提示槽使用 `Home.Status.Notice`。模拟请求状态映射覆盖单请求、多请求、最近失败和空闲；500 DIP 响应式状态下四个常驻语义父元素仍存在，次要文本按契约折叠。
- 最终 Debug x64 clean rebuild 已通过：VS 输出为 `1 成功，0 失败，0 最新，0 已跳过`，`build_status` 为 Done 且 FailedProjects=0，生成 `bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\AIPromptManager.dll`。当前 VS Error List 仍显示一组与实际已保存源码和成功编译冲突的旧设计时诊断，判定为未刷新的诊断缓存，不作为编译结果。
- 关闭期 `Microsoft.UI.Xaml.dll` 的 `0xc000027b` / JIT 竞态已进一步收敛为“视觉树卸载或 VS 终止调试后，动画取消注册、迟到 Loaded/Unloaded/SizeChanged/ViewChanged、对话框或计时器继续触碰 XAML”。`AppMotion.AbandonForTeardown` 只从活动表移除并完成托管任务，不调用 `Storyboard.Stop` 或读写依赖属性；主窗口、设置窗口、设置页和工作台均先建立 teardown gate、放弃活动动画并解绑托管事件，再取消生命周期操作，Owner close 不再提前清空视觉树。该次冻结快照的 Debug x64 构建为 `Done`、`FailedProjects=0`，Build 输出 `1 成功、0 失败`；当时仍存在的 `SettingsView._isLeaveDialogOpen` 未使用警告已在后续关闭链收口中删除。UI Automation 当前冻结快照通过“设置有未保存修改后 VS debugger_stop”8/8（最后 3 次从停止前开始每 50 ms 采样）、“设置刚显示即正常关闭主窗口”5/5、“直接正常关闭主窗口”3/3，以及“独立开关设置 5 次、每轮主窗口仍可用后退出”5/5；受监测的停止调试与普通关闭全过程均未观察到 `vsjitdebugger`，20:15 之后无新增 AIPromptManager Application Error、.NET Runtime 或 WER 事件。测试未保存配置、未点击连接测试且未触发真实模型请求。该结论只对应当时冻结快照；用户随后在同日 22:06、22:07 和 22:09 再次复现相同异常，不能继续把该矩阵视为当前关闭链路已通过。

- 工作台会话模型覆盖的集成快照已通过解决方案构建：`build_status=Done`、`FailedProjects=0`，VS Error List 为 0 错误、0 警告。静态核对确认两个工作台构造入口均注入供应商服务，真实项目与临时工作台均订阅/退订选择事件，六个现用模型调用入口携带请求快照；设置页只改变连接圆点状态，没有改变原两列布局或默认设置控件。
- 设置连接状态圆点的 dirty 同步缺陷已修复：供应商列表项改为可观察状态，只有已保存且验证成功的配置显示成功绿色；当前编辑产生未保存更改时，列表与编辑区均回到中性灰色，列表文案更新为“有未保存更改 · 保存后需重新测试”，取消或重新加载后恢复保存态。原 `276 + 16 + *` 两列布局、默认模型和默认思考控件未改变。修复后主 Agent 解决方案构建为 `Done`、`FailedProjects=0`、Error List 0 错误/0 警告，x64 Debug DLL SHA-256 为 `F9B1742FBFB44E33AC32CE90EBD74775ABB80693BD298E7BAAA2C637D190689A`；独立 QA 静态复审未发现新的 P0–P3 缺陷，质量门禁因缺少当前冻结快照的运行态 UIA/截图证据保持 `CONDITIONAL`。

- 设置窗口打开时的间歇性 `NullReferenceException` 已修复：供应商列表 DataTemplate 不再把可观察状态直接绑定到 `StateTrigger.IsActive`，改为灰色底点与绿色覆盖点叠放，并通过 `ConnectionAvailableOpacity` 保留“已保存且验证成功且无未保存草稿时为绿色”的实时语义。修复后的 Debug x64 解决方案构建为 `Done`、`FailedProjects=0`，Error List 为 0 错误/0 警告；在正确 VS 调试进程中，设置窗口构造、激活、`LoadAsync` 与主状态刷新均未再触发异常，Win32 确认窗口可见，UI Automation 确认 `Settings.Window.Root`、模型服务页与供应商列表可达，`PrintWindow` 生成 1680×1140 截图并实际检查为深色两列设置页、连接成功圆点为绿色。验证未点击连接测试、未保存或改写供应商配置。
- 项目中心关闭时的“草稿尚未保存”误判已修复：关闭守卫仍会刷新所有缓存工作台以保护真实草稿，但普通 `Unloaded` 只表示 View 离开视觉树，不再否定已经成功的自动保存结果；已卸载工作台也不会在失败回滚或生命周期解锁时触碰 XAML。真实校验、存储或写盘失败仍保持关闭拦截，并优先显示具体保存错误；无具体错误时兜底文案会指出项目名和“自动保存”语义。修复后的 Debug x64 解决方案构建为 `Done`、`FailedProjects=0`，Error List 为 0 错误、0 警告。
- 用户在设置窗口保持打开时关闭应用，于同日 22:06:33、22:07:28 和 22:09:23 触发新的 Application Error 1000：故障模块均为 `Microsoft.UI.Xaml.dll 3.2.3.0`，异常码 `0xc000027b`，偏移 `0x00000000003a9c5d`。关闭链路现已从交叉布尔补丁收敛为 `Open → IntentPending → TeardownCommitted → NativeCloseCommitted → NativeTeardownComplete` 单一状态机；`TeardownCommitted` 在任何托管清理开始前建立，设置页、设置窗口和主窗口会逐项执行并汇总清理结果，只有全部关键清理成功才允许原生关闭，失败时保持关闭门禁且不再恢复或绕过协调器；设置页会在取消 lifetime token 前先从 `AppMotion` 活动表放弃 Onboarding/Editor 过渡，避免 cancellation 回调在销毁期调用 `Storyboard.Stop` 或改写视觉属性；无超时的缓存任务必须同时观察 `Window.Closed`、`AppWindow.Destroying` 和 HWND 失效，3 秒仅限制单次 owner 关闭请求，超时不会清空设置窗口引用或自动续关主窗口。MainWindow 只在缓存任务真实完成后释放同一设置窗口引用，关闭期间也不会重新激活、导航或创建设置窗口。设置页在关闭意图建立时同步禁用承载表单的 `PageScrollViewer`，阻止指针、键盘和 TwoWay 草稿输入；已排队的导航、选择、保存、删除、验证和存储操作受统一 gate、第二次未保存确认以及最终无 await 复检保护，用户取消关闭时恢复编辑。同步删除只写不读的 `_isLeaveDialogOpen` 及旧的零调用关闭补丁。当前 VS Debug x64 生成输出为 1 成功、0 失败，Error List 为 0 错误、0 警告。当前桌面会话仍只能取得 `MainWindowHandle=0` 且 UIA 无顶层元素；停止本轮正确调试进程后近 20 分钟 Application 日志无新增 AIPromptManager/.NET/WER 事件，但这不等同于“设置保持打开 → 正常关闭主窗口”的可见桌面回归通过。

- 2026-08-08 的工作流 v5 集成已完成：阶段顺序改为 `Brief → ScriptDraft → ReferenceAssetsDraft → ShotDraft`；参考设定先独立生成，分镜随后基于剧本与参考设定联合生成并原子回填使用映射。参考设定卡采用 760 DIP 的左文字/右媒体布局，缩略图与模态预览均使用 `Uniform`，支持 PNG/JPEG 选择与拖入。Agent 同时支持单卡与完整阶段目标，阶段候选在应用前展示完整卡片、增改删摘要、字段差异、镜头关联和图片影响，并以一次写入、一次 `WorkspaceRevision` 增量提交。schema v5 使用独立 v4 类型显式迁移旧数字阶段；正常只读打开不改盘，首次后续成功保存才写 v5 并保留旧主文件为 `.bak`。两轮独立 QA 先发现并推动修复剧本按钮旧绑定、阶段目标/提案旧校验和图片预览 teardown 三项缺陷，复审后未发现新的 P0–P3；VS MCP 构建为 `Done`、`FailedProjects=0`、Error List 0/0，最新快照的 `dotnet build -c Debug -p:Platform=x64 --no-restore` 为 0 错误、0 警告。QA 仅打开项目中心，通过 UI Automation 定位根、创建、搜索和三段状态栏并取得深色界面截图；测试前后 7 个既有项目文件、备份和图片的路径、长度、时间戳与 SHA-256 清单一致，未发送模型请求、未修改项目或配置，测试进程已正常关闭且无残留。
- 2026-08-09 参考图片单图预览已从 `ContentDialog` 改为工作台根布局中的唯一模态覆盖层：宽、高分别以当前可用区 80% 为上限，按图片固有比例计算图像宿主，窗口 `SizeChanged`/`XamlRoot.Changed` 只重算同一实例；加载、失败、下载、Esc、焦点恢复和 owner teardown 均受统一 gate 保护。VS MCP 项目构建为 `Done`、`FailedProjects=0`、Error List 0/0，显式 Debug x64 构建为 0 错误、0 警告。独立 QA 按最新 WinSta0 规则动态发现 self-contained x64 运行实例 PID 46100、HWND `0x1D0F74`，`AutomationElement.FromHandle` 第 1/5 次成功；运行树中预览 Overlay、Panel、Content 均恰好 1 个，Panel 为 1054×817、相对 1409×1021 Overlay 高度约 80%，中心误差不超过 0.5 px，994×559 横图使用 `Uniform` 完整显示且无裁切、拉伸或偏移。下载与关闭按钮可达，关闭后 Overlay 数量为 0；`PrintWindow` 截图已实际检查。测试前后 8 个项目主文件、备份和附件的路径、长度、时间戳及 SHA-256 均一致，未下载、导入、删除或发送模型请求。窗口缩放后的同实例重排、下载取消/字节一致性及预览打开时 owner-close 仍待专项复验。
- 2026-08-09 工作流 v6 已增加 `SegmentDraft`：分镜阶段保存当前项目的视频模型单次生成上限，确定性分段器按“最少段数、平方差均衡、前段较长”的顺序规划连续段落，仅在超长单镜头内部切片；Agent 只填写和修订段落生成描述与镜头风格提示词。成功生成后分镜冻结，重新编辑分镜清空段落但保留分镜、参考设定、图片和项目上限。段落单卡与整个阶段均支持两段式 Agent 提案，结构字段不可由 Agent 改写。schema v6 使用独立 v5 类型显式迁移，旧项目只读打开不改盘。主 Agent 与独立 QA 的 Debug x64 构建均通过，最终结果为 0 错误、0 警告；分段、原子性和兼容读取代码门禁通过，运行态 UIA 与隔离迁移写回矩阵仍按下方边界待补。
- 2026-08-09 Debug 双启动模式已修复：先前把整个 Debug 固定为 `WindowsPackageType=None`，虽然消除了普通 Unpackaged F5 的 `REGDB_E_CLASSNOTREG`，却使 `AIPromptManager (Package)` 无法生成 `AppxManifest.xml` 并触发 `DEP1560`。当前 `Properties/AIPromptManager.DebugLaunchProfile.targets` 在 `.csproj.user` 之后读取 `ActiveDebugProfile`，先解析 Package=`MSIX` / Unpackaged=`None`，再显式续接原有 WinUI 与 MSIX `CustomBeforeMicrosoftCommonTargets` 导入链，避免覆盖 SDK/NuGet 注入的构建逻辑；未知 VS profile 会在 `PrepareForBuild` 前失败并给出明确错误。主 Agent 已在同一 `Debug x64` 下分别执行 Clean、构建和真实 VS F5：Package 生成精确路径 `bin\x64\Debug\net8.0-windows10.0.19041.0\AppxManifest.xml` 并从 `AppX\AIPromptManager.exe` 持续运行，Unpackaged 显式编译为 0 错误、0 警告并从普通 `AIPromptManager.exe` 持续运行；对应 Unpackaged 时间窗没有新的 `REGDB_E_CLASSNOTREG`、`0xe0434352` 或 AIPromptManager Application 事件。Package Debug 仍使用官方 `GenerateAppxPackageOnBuild=true`，但 `AppxPackageDir` 已重定向到 `bin\<Platform>\<Configuration>\<TFM>\AppPackages\`，不再在项目根生成或展示 `AppPackages`；原有约 399.5 MB 的 x64/ARM64 根目录测试包已安全删除，多架构项目与发布配置保持不变。显式 x64 Package 构建已确认 MSIX 写入重定向目录且项目根目录保持不存在，结果为 0 错误、1 条缺少 `mspdbcmf.exe` 因而未生成符号包的环境警告。portable profile 继续独立使用 self-contained，不受启动 profile 切换影响。
- 2026-08-09 段落卡已按批准的紧凑结构重排：卡片固定为 640 DIP、20 DIP 内边距，标题、时间范围与“选择”按钮同排；生成描述、画面段落和镜头风格提示词均为随内容自然撑高且无内部滚动的文本框，其中画面段落现绑定段落级 `VisualDescription`，可直接编辑、复制并进入现有 500 ms 自动保存；新段落和旧 v6 缺字段项目仍按时间切片与 `Shot.Description` 生成原有默认文本，用户修改不会回写 `ShotSlices`、`Shot.Description` 或 `Shot.Prompt`。段落底部的关联参考设定改为“本段参考素材”单项展开列表：行头显示类型标记、名称、canonical 参考设定编号/类型和真实图片数量；同一段落最多展开一项，展开区直接显示 canonical 顺序首张参考图、文件名、像素尺寸、预览同步状态或缺图提示，并可复用现有大图 overlay。展开、收起和打开大图不会切换或清空 Agent 目标，也不会滚动、聚焦或平移工作区；参考设定重建、图片替换或删除后的表现信息继续从同一 canonical ViewModel 同步。段落根卡和选择按钮都携带稳定 `SegmentId`，选择按钮、卡体 Tapped 和文本框 GotFocus 不再依赖模板运行时 `DataContext`；卡体在 `Loaded` 时用 `AddHandler(TappedEvent, ..., handledEventsToo: true)` 捕获已被子级文本框处理的点击，按钮来源也会先终止冒泡，避免外层画布随后清空目标。`Unloaded`、视觉树 teardown、owner close 和 `Dispose` 均会解绑。后续段落生成和单卡/阶段修订提示词要求生成描述保持一至三句、镜头风格只写镜头语言，并禁止在可见正文中复述 Guid、内部字段、完整镜头 Prompt 或参考设定 Prompt；既有项目文本不会被静默清洗。VS MCP 项目构建为 `Done`、`FailedProjects=0`，显式 `Debug x64` 构建为 0 错误、0 警告；XAML XML、事件闭合和差异空白检查均通过。此次参考素材展开列表已通过静态 QA；由于当次 VS 启动未保留可关联进程，运行态 UIA 与截图验收仍待在可持续运行的 Debug x64 实例上补齐。
- 2026-08-10 段落参考素材展开区已补齐 canonical 多图浏览：0–8 张图片按稳定顺序显示缩略图，切换仅改变该段落卡的当前预览，不改变 Agent 目标或画布位置；主图、文件名、尺寸、同步状态、预览按钮及其 AutomationName 均随当前图片更新，折叠再展开保留选择。展开详情改用 `x:Load`，折叠时真实卸载包含主图与缩略图列表的视觉子树；owner close 会在 teardown gate 前同步折叠所有段落参考素材。独立 QA 在同一 `Debug x64` Package PID 44456 / HWND `0x4210B8` 中确认“暖暖”显示 2 张缩略图、切换 `Head2.png` 后显示 `3000 × 3000` 与“已同步 · 可用”、折叠卸载、重开选择保持和单实例大图预览均通过；保持 accordion 展开后正常关闭，精确 PID/时间窗内 Application Error、.NET Runtime 与 WER 匹配事件均为 0，未再出现 `Microsoft.UI.Xaml.dll` 的 `0xc000027b`。测试前后项目 JSON、备份和附件的路径、长度、时间戳与 SHA-256 均一致，未保存项目、修改附件、下载图片或发送模型请求。
- 2026-08-15 段落“画面段落”已从只读投影升级为段落级可编辑内容 `VisualDescription`：`ShotSlices` 继续只保存镜头序号与时间边界，文本编辑不解析或修改结构，也不回写上游分镜描述；新段落沿用原格式生成默认文本，旧 schema v6 缺失字段时在读取验证前确定性派生并在下次保存写入，schema 版本保持 v6。文本框使用 TwoWay/PropertyChanged 并复用 500 ms 自动保存；Agent 单卡与整阶段修订仍只修改生成描述和镜头风格提示词，并显式保留人工画面段落。VS MCP 项目构建为 `Done`、`FailedProjects=0`；显式 `Debug x64 --no-restore` 构建为 0 错误、0 警告。真实输入、重开回读与提案保留由用户进行视觉与交互验收。

### 尚未验证

- 真实鼠标从 Explorer、桌面或云盘拖入，以及从 canonical/段落缩略图拖回 Explorer 或桌面的端到端 Shell 手势由用户执行；重点覆盖 PNG/JPEG 合法批次、PNG+TXT 混合批次零导入、相同图片重复跳过、同名不同内容并存、取消拖出以及目标复制后的字节一致性。当前构建与代码审查不能替代这些跨电脑、跨 Shell 的真实手势验证。
- 段落拆分阶段的独立 QA 已完成代码门禁：Debug x64 构建为 0 错误、0 警告；`15+15`、`10+10+10`、超长单镜头 `6+6+2`、连续覆盖、稳定 Id、均衡和平局规则均通过当前编译产物验证，静态审查未发现 P0–P2。按最新 WinSta0 流程已取得真实 UIA 根和工作台截图；前三阶段按钮运行时可达，`Workbench.Shots.SelectStage` 单次 Invoke 后等待 1.2 秒仍保持“已选择为 Agent 当前上下文”，未被画布清除；最大秒数输入、错误区和段落生成入口也已在运行树中定位。真实 v5 文件只读打开期间用户数据哈希保持不变；隔离 v5 首次保存写 v6/`.bak` 字节证据、失败注入的真实磁盘零部分写入，以及依赖合法 `SegmentDraft` 夹具的第四阶段按钮、段落卡、Agent 段落上下文、编辑/回退/提案与完整四阶段截图仍待隔离环境补测，且不得消费真实模型或改写用户现有项目。
- 段落选择与关联参考设定跳转已在同一 VS `Debug x64` Package 进程中通过限定运行复验：动态发现 PID 48296、HWND `0x8D09D6`，`AutomationElement.FromHandle` 第 1 次成功；单次 Invoke 段落 01 的“选择”按钮并等待 1.2 秒后，卡片名称保持“已选择为 Agent 当前上下文”，文本框取得焦点后选择仍保留。点击“关联参考设定：人 暖暖”后，Agent 目标切换到 canonical `参考图设定 01`，对应卡片进入可见区且 `IsOffscreen=false`。两次 `PrintWindow` 均得到 1770×1140 截图并已实际检查：段落阶段和目标卡为青蓝选择态，参考设定跳转后 canonical 卡片高亮可见。该复验没有保存文本、调用模型、导入/删除/下载图片或关闭产品窗口；普通鼠标点击卡片空白区域的指针手势仍应由人工补一次，但其显式 Id 路由已完成静态核对。
- 当前工作台会话模型/思考选择与连接状态圆点仍待可见桌面的限定运行复验：需覆盖保存态绿色、dirty 后列表/编辑器同时灰、取消后恢复，以及工作台切换 provider/model/reasoning 后 `Home.Status.Model` 即时更新、返回项目中心恢复设置默认、重新进入缓存 View 保留当前会话、进程重启恢复设置默认。复验不得保存供应商配置、点击连接测试或发送任何模型请求，并应保留 UI Automation 与 PrintWindow 证据。
- 自定义存储仍待补测 selected parent 自身为 junction 及 junction 位于祖先路径两种场景；本轮夹具的 `mklink /J` 参数引号错误，junction 实际未创建，因此没有把夹具失败归为产品缺陷。
- 仍未覆盖 UNC/SMB、FAT/exFAT、云盘 reparse、ACL 拒绝和 Stage 后重启前重新映射 `SUBST`；任何无法取得稳定目录身份的路径应保持 fail closed。
- 设置页仍待 UI Automation 与窗口截图验证父目录选择、实际 `<Parent>\AIPromptManager` 预览、pending/restart/failed/unavailable 文案，以及小窗口下的完整可达性。
- 五类供应商尚未使用真实外部服务执行成功、失败与限流矩阵；本轮为避免消耗或暴露用户模型配置，没有触发任何连接测试请求。设置验证卡与底部状态栏已通过真实 WinUI 实例的调试上下文检查，但 VS 启动窗口与当前 shell/UI Automation 会话之间存在桌面可见性边界，因此没有取得本轮可接受的 PrintWindow 截图，不能据此声明最终像素级视觉验收完成。
- 先前关闭生命周期矩阵曾覆盖空闲主窗口、设置刚显示时关闭主窗口、设置有未保存修改时强制停止调试及反复开关设置，但用户后续复现证明该矩阵不足以排除间歇竞态。当前三条件 native teardown barrier 仍需在可见桌面重复执行“保持设置窗口打开 → 关闭主窗口”，并监测 JIT、Application Error 1000 与残留进程；本轮 VS 启动窗口未暴露给当前 UI Automation 会话，因此该正常关闭行为明确标记为未验证。若修复后仍复现，应在弹窗关闭前保留时间点并采集 native/full dump。Agent 面板动画、真实长时模型请求和草稿保存失败必须保持窗口开启三种关闭门禁也仍未覆盖。

- 卡片卸载修复仍待隔离项目数据的运行态回归：在 `ShotDraft` 专用测试项目中分别从阶段按钮和 Agent 面板连续执行重新编辑参考设定，覆盖快速确认/取消、面板展开/收起和视图切换；需确认进程不再中断、剧本与参考设定及附件保留并恢复文字编辑、分镜和关联按契约清除、选择保留且没有自动模型请求。不得用 Nikki/Nikki2 承担该破坏性测试。
- 新画布已取得一次可见桌面运行证据：Nikki 的剧本、参考设定、分镜三阶段、两个连接器、三组虚线框、点阵背景、32% 缩放 HUD 和分镜阶段青蓝选择描边均由 UIA 与 `PrintWindow` 确认。完整视觉矩阵仍需在隔离 `SegmentDraft` 夹具下覆盖 100%、缩小、放大及横纵偏移，检查四阶段虚线框、三个连接器、640 DIP 段落卡和 Agent 段落上下文；还需覆盖拖入 PNG/JPEG、下载取消与原文件导出、预览打开期间立即关闭 owner/unload、第四阶段按钮单次 Invoke 及完整 Tab/Shift+Tab 顺序。
- Brief 居中修订后的桌面矩阵仍待复验：默认 Agent 收起时整组与 Composer 相对 `WorkbenchContentHost` 的水平/垂直中心误差、Agent 停靠展开后相对剩余主列居中且不重叠、800×650 短窗口滚动及输入/发送按钮可达，以及 `Workbench.Initial/Input/Send` 与 `Workbench.Agent.ServiceState` 的运行时 UI Automation 可定位性；需同时保留最终窗口截图。
- 锁定 Agent 目标仍待可见桌面运行态复验：在 `ShotDraft` 分别选择剧本和参考设定，验证锁定说明、禁用输入/发送、`Workbench.Agent.Context.ReopenScript` / `ReopenReferenceAssets` 可达；验证默认取消不改变文件、阶段、修订号、选择和未发送文字；验证确认后的精确级联清理、选择与文字保留、输入聚焦且无自动模型请求，并保留 UIA 结果和 PrintWindow 截图。
- 真实供应商成功返回后的 Agent 单卡/阶段提案、应用/放弃以及“剧本 → 参考设定 → 分镜 → 段落拆分”完整端到端内容质量；当前未主动消耗用户模型请求。
- Agent turn 的跨进程重启恢复、30 分钟提案 TTL 实际等待、并发 waiter 取消、写盘失败保留候选、旧 v4/v5 缺字段样本和真实 v1/v2/v3/v4/v5→v6 首次写回及 `.bak`；还需隔离 fixture 验证阶段提案任一卡无效时零部分写入、同 Id 图片哈希保留和删除资产成功提交后的附件清理。
- 真实长时模型请求期间返回、删除、关闭和项目切换的动态门禁；相关状态机和 UI 绑定已通过代码审查与编译。
- 本轮桌面前景权限下无法动态注入 `Esc`（`SendInput=0`、UIA 焦点为空）；`RootGrid_KeyDown` 的 `Escape → ClearAgentTarget()` 路径已静态核对，但实际键盘手势仍待桌面专项测试。
- 精确 1770×1140@96 DPI 仍未稳定复现：测试控制端发生坐标虚拟化，实际窗口为 2655×1710；仅完成宽窗固定 Agent、两个阶段箭头和深色主题的定性检查，未把精确尺寸声明为已覆盖。
- 参考图片伪扩展名、15 MiB 超限、9 张超限、磁盘耗尽、ACL 拒绝、文件占用和孤立文件清理的完整运行时故障注入，以及导入后跨进程重启恢复。
- 中键拖动、`Space`+左键拖动、`Ctrl+0`/`Ctrl+1` 实际按键手势、20%/200% 极限缩放、高对比度、完整键盘焦点顺序、屏幕阅读器、系统关闭动画的实机分支和逐帧动效审美验收。
- 项目卡真实鼠标双击手势；显式“打开”入口和双击事件绑定已验证。
- Unpackaged 存储回退、x86/ARM64、Release trimming、最低支持 Windows 和干净机器安装。

### 已知问题与低风险

- 用户显式点击“适应全部”时仍会同时按宽度和高度缩放；纵向很长的镜头与参考设定列可能降到约 20%–27%。首次进入已改为只按横向宽度适配，不再自动触发该不可读比例；未来若要调整“适应全部”的产品语义需另行确认。
- `ProjectJsonStore` 当前不会回收已删除项目对应的 `_projectGates` 条目；大量不同 Guid 的创建/删除只会在当前进程生命周期内增长。
- 图片删除和上游回退后的物理文件清理是 best-effort；JSON 状态先保持正确，极端 I/O 失败可能留下不再被引用的孤立文件。
- UI Automation 和窗口截图验证主要功能与布局，但不能完全替代人工审美与可访问性专项验收。
- 自定义存储采用保守的 fail-closed 路径策略：任一已存在祖先是 reparse point 或目录身份不可稳定取得时都会拒绝使用。部分云盘、mount point、网络路径或特殊文件系统可能因此不可选，支持范围以运行测试结果为准。

## 6. 后续产品与架构决策

- 是否为脚本、镜头和参考设定增加版本分支、撤销、差异比较与发布快照。
- 项目重命名、归档、日期筛选、项目导入导出和跨设备同步。
- 跨项目素材库、参考图片复用、标签、模板和提示词搜索。
- 在当前 OpenAI-compatible 非流式工作台客户端之上增加流式响应、取消 UI、模型自动发现、非 OpenAI 协议的工作台消费、限流可观测性和更完整的能力探测；连接验证已覆盖五类协议，但不等同于工作台已支持这些协议。
- 参考设定当前按 `SourceShotSequences` 与镜头形成多对多关系，并在画布中只呈现一张 canonical 卡；未来是否允许用户手动修改关系、卡片排序或图布局位置。
- 供应商配置导入导出、云同步、跨设备密钥迁移和团队协作。
- 是否从固定深色扩展为跟随系统或手动主题切换。
- 为 keyed lock 增加引用计数和并发删除测试。
- 自动化测试结构和发布质量门禁。

## 7. 开发协作

### 2026-08-13 Phase 2 工程分层与发布收口

- 托管应用继续保持一个 WinUI 3 `csproj`，源码已移动到真实物理分层：`Application/**` 承载用例、契约和业务校验，`Infrastructure/**` 承载项目 JSON、应用数据位置、供应商安全存储和运行时集成，`Presentation/**` 承载 Shell、Settings、Workbench 与共享表现基础设施。解决方案不再包含 portable-only C++ 启动器项目；namespace、公开类型名、XAML `x:Class` 和持久化 schema 均保持不变。
- 设置页把供应商编辑选项、模型草稿、供应商列表项和连接验证呈现拆到独立职责文件；工作台把执行状态、模型选择、Agent 提案展示类型以及 10 个镜头/参考设定/段落 item 与 occurrence 表现类型拆到 `Presentation/Workbench/Items/**`。主工作台 ViewModel 已由约 6400 行降至约 4800 行；该批只做机械移动，不改变绑定和业务语义。
- `ProjectStorageModels.cs` 已按 current schema、Legacy V5/V4/V3/V2/V1 和 `ProjectJsonSerializerContext` 拆为七个职责文件；39 个持久化类型、成员顺序、JSON 标注与六组 source-generator 入口保持原样。该拆分不改变 schema v1-v6、迁移规则或写盘格式。
- `ProjectJsonStore` 的进一步 partial 拆分曾在机械迁移时暴露 Unicode 转码风险，已完整恢复到 schema v6 的单文件权威实现；没有为追求文件数量而保留损坏或假兼容代码。后续只有在能保持原始字节并独立构建时再继续拆分。
- Visual Studio 的 `win-x64` Folder Publish profile 让 `PublishDir` 与 `PublishUrl` 统一指向 `bin/AIPromptManager-win-x64/publish`，直接使用 .NET SDK 的标准 unpackaged、self-contained 文件图；不再把发布项映射到 `runtime/`，也不再构建或复制第二个启动器。`DeleteExistingFiles=false` 用于保护运行后可能出现的安装旁 `Project/`；该目录不属于发布资产，也不会进入正式 ZIP。x86/ARM64 profile 继续保留。
- 已批准的 1.2.0 分发顺序为“正式签名 MSIX 主发布、portable ZIP 备用”。签名渠道、生产 Publisher 与可信证书尚未冻结前，不得把 unsigned/test-signed MSIX 当作正式资产；当前 GitHub workflow 仍只实现 portable，MSIX 主发布链必须在签名渠道确认后补齐并独立验收。
- 段落卡选择已改为由 `ItemsRepeater.ElementPrepared`、`ElementIndexChanged` 和 `ElementClearing` 维护当前 realized 元素与稳定 `SegmentId` 的双向映射，不再把回收元素的 `Loaded`、`Tag` 或旧索引作为身份权威。独立 QA 在同一 Debug x64 运行实例中验证段落 01/02 依次选择和画布垂直滚动 `0 → 100 → 0` 后再次选择均正确互斥，不再出现点击 01 高亮 02 的反转。
- `Segment` / `SegmentStage` 提案应用使用专用原位投影：先验证目标、非段落内容深等值、全部段落结构及单卡非目标内容，再仅更新 `GenerationDescription` 与 `CameraStylePrompt`。该路径不清空或重建 `Segments`、参考设定、图片附件或 `BitmapImage`，因此保持 accordion 展开项、当前图片和已解码缩略图，消除提案应用造成的空图重载闪烁；真实上游结构变化仍走完整工作区重建。最终显式 `Debug x64` 构建为 0 错误、0 警告，QA 复审未发现新的 P0–P2。受“不得发送模型请求或改写真实项目”约束，真实提案应用瞬间的逐帧闪烁仍由人工回归补充验证。
- 工作台参考图片的常驻预览改为最长边不超过 640 physical pixels 的等比缩略图，原始像素尺寸由 `BitmapDecoder` 独立读取并继续显示；大图覆盖层每次打开单独读取原文件，关闭、切图、视图卸载或窗口退出时取消迟到结果并清空全分辨率 `Image.Source`，不把原图位图长期保存在附件 ViewModel。canonical 参考设定负责释放其附件 VM，完整工作区替换和最终退出均先释放段落借用关系再释放图片；下载、拖入与拖出仍使用项目内原文件。卡片选择触发的多项 `PropertyChanged` 通过同一 `DispatcherQueue` turn 合并为最多一轮全页视觉刷新，保留 ItemsRepeater 元素准备/清理时的即时选择同步。该性能修复已通过 VS 项目构建和显式 `Debug x64` 构建，均为 0 错误、0 警告；反复选择段落卡、稳定期内存、预览释放和 VS 黄色诊断事件仍以本轮独立运行 QA 结果为准。
- 段落、镜头、参考设定和阶段的 Agent 目标切换使用独立的轻量视觉刷新：仅更新选择描边、Agent 上下文/锁定提示及相关 UIA 属性，不再进入整页 `UpdateVisualState`，因此不会因卡片选择重建世界坐标点阵、重新执行首次画布适配或重绘包含缩略图的段落卡背景。同一目标的重复点击保持无操作；段落 realized 元素映射仅由 `ItemsRepeater.ElementPrepared / ElementIndexChanged / ElementClearing` 生命周期维护，不在每次选择时重新注册事件。该修复已通过 VS 项目构建及显式 `Debug x64` 构建，均为 0 错误、0 警告；反复选择的内存曲线和瞬态缩略图视觉由后续独立 QA 复验。
- 参考图片常驻呈现进一步按用途隔离：每个 canonical 图片附件分别维护最长边 192 physical pixels 的稳定缩略图源和 640 physical pixels 的稳定详情图源，两者各自独立解码且成功后只赋值一次；全分辨率 overlay 继续使用第三份按需临时图源。canonical 与段落卡的小图统一绑定缩略图源，段落当前主图只绑定详情图源；最多 8 张的小画廊使用非虚拟化 `VariableSizedWrapGrid`，外层段落 `ItemsRepeater` 与详情 `x:Load` 内存边界保持不变。段落引用图片集合按稳定图片 Id 原位增删、替换和移动，不再通过 `Clear` 制造瞬时空集合；重复选择同一图片保持无操作，只有当前图片实例实际变化时才通知主图和元数据。该结构性修复未改持久化、拖放或下载契约，已通过 VS 项目构建及显式 `Debug x64 --no-restore` 构建，均为 0 错误、0 警告；缩略图视觉稳定性由用户人工验收。
- 参考图片传输提示已从工作台顶部迁入主窗口底栏中央 `Home.Status.Notice`；旧 `Workbench.ReferenceAssets.Images.TransferStatus` 与 `ReferenceImageTransferStatusVisibility` 已移除。`MainWindow` 只订阅并呈现当前活动工作台，删除项目、切回项目中心和窗口关闭路径会清空或成对退订；本地错误继续由工作台 `FeedbackInfoBar` 独占。两份 XAML 均通过 XML 解析；显式清理旧 x64 XAML 生成物后，`dotnet build --no-restore -c Debug -p:Platform=x64` 为 0 错误、0 警告。VS MCP 本轮仍错误映射到 ARM64，因此未将其作为 x64 验收，也未启动 ARM 产物；底栏实际像素和导入结果展示由用户人工复验。

- 工作台画布现在由唯一的 `CanvasViewportFrame` 管理固定四边：Frame 不再叠加外边距，只使用 8 DIP 实布局 `Padding` 与 `ShellBrush` 背景；点阵层、`WorkflowScrollViewer` 和 HUD 位于同一 Frame 内，点阵与 ScrollViewer 自身 `Margin=0`，HUD 使用 10 DIP 内距以保持原有约 18 DIP 的右下位置。先前覆盖内容和滚动条的四向渐变层及相关主题资源已删除；响应式布局也不再同步多份 viewport Margin。`WorkflowStack` 的世界内容边距与 HUD 尾距继续独立承担滚动内容语义，不再被解释为固定视口边缘。`CanvasViewportMetrics` 优先使用最终 `ViewportWidth / ViewportHeight`；停靠 Agent 由 Grid 自然扣除，覆盖 Agent 只按相对画布的真实遮挡范围和 Frame 内距扣除。普通按钮、键盘与滚轮缩放保持当前 `VerticalOffset`，只围绕横向锚点调整 `HorizontalOffset`，避免缩放操作无意把顶部内容推离视口；显式纵向滚动、平移、重置、适配和 `BringIntoView` 语义保持不变。最终四边像素一致性、200% 缩放及 Agent 展开/收起状态由用户人工验收。

### 2026-08-12 版本 1.2.0 与 portable 发布契约

- 应用语义版本统一为 `1.2.0`，程序集、文件、Package identity 与应用 manifest 使用四段式 `1.2.0.0`；正式 tag 必须为 `v1.2.0`，GitHub Actions 会在发布前严格核对 tag 与项目版本。
- 版本 1.2.0 的第一批整理只删除全仓确认零引用且不承担迁移兼容的代码，并把参考图片文件存储从 `ProjectJsonStore.cs` 机械拆到同一命名空间下的独立文件；随后 Phase 2 已按上节完成物理分层和首批表现类型拆分。schema v1-v6、错误枚举与数据兼容入口保持不变。
- `Properties/PublishProfiles/win-x86.pubxml`、`win-x64.pubxml` 和 `win-arm64.pubxml` 进入版本控制并保留多架构发布能力；当前 portable 自动化只验收 Release x64。`win-x64` 显式使用 `WindowsPackageType=None`、`SelfContained=true`、`UseAppHost=true`、`WindowsAppSDKSelfContained=true`，并关闭 trimming、single-file 与 ReadyToRun；这里的 `UseAppHost` 是 .NET SDK 生成标准应用 EXE 的官方属性，不代表仓库中存在自制 `AppHost` 项目。
- 自制 C++ `AppHost`、`Properties/AIPromptManager.PortablePublish.targets`、内部 SHA 映射脚本和 layout v3 校验器已从正式链路删除。`scripts/Publish-Portable.ps1` 是本地与 CI 共用的外层入口：它在独立干净 staging 中调用同一个 `win-x64` profile，验证标准平铺 self-contained 结果后生成 `AIPromptManager-1.2.0-win-x64-portable.zip`、外部 `.zip.sha256` 和 schema/layout v4 `package-metadata.json`。
- portable ZIP 根直接包含 SDK 生成的 `AIPromptManager.exe`、托管程序集、WinUI/Windows App SDK/.NET 运行时 DLL、WinMD、PRI、Assets 和语言目录；没有外层 launcher、`runtime/AIPromptManager.exe` 或第二个应用进程。默认 Unpackaged 项目数据根仍为应用目录下的 `Project/`，它不进入发行包。
- 先前的同进程 `hostfxr` 宿主、C++ 薄启动器/layout v3 和官方 WinUI single-file 探针均已退出正式链路。当前选择微软支持面最稳定的标准 self-contained 文件夹发布；如果未来要隐藏依赖，应使用签名 MSIX 或独立安装器提供开始菜单入口，而不是再次重排 WinUI 运行时文件。
- 标准平铺发布已通过 Visual Studio amd64 MSBuild 对 `win-x64` profile 的真实 `Release x64` Publish：0 警告、0 错误。外层包装器生成的 `AIPromptManager-1.2.0-win-x64-portable.zip` 含 510 个文件，根目录存在 SDK 生成的 EXE/DLL/PRI，`runtime/`、PDB 与 `Project/Providers` 用户数据均为 0；ZIP SHA-256 为 `0b8204d6fae307322ef3884376e92bbf5aa3d3b4f5b1145122fde7c698f6c455`，与外部 SHA 和 metadata 一致。MSBuild 只读求值确认 VS 页面目标 `PublishDir/PublishUrl` 均为 `bin/AIPromptManager-win-x64/publish/`。独立 QA 从 ZIP 解压根直接启动唯一 `AIPromptManager.exe`，进程在 5.5 秒后仍存活且可响应，13 个项目中心稳定 AutomationId、1770×1140 `PrintWindow` 深色界面、正常关闭退出码 0、用户数据前后哈希不变及测试时窗零 Application Error/.NET Runtime/WER 事件均通过；VS 重载后解决方案项目列表也只剩主项目。当前仅尚未远程重跑 GitHub Actions。旧 layout v3 的文件数量、哈希与双进程 QA 证据不再代表当前发布架构。
- 旧 GitHub Actions 失败发生在 custom MSBuild target 调用 Windows PowerShell `Get-FileHash` 的内部 checksum 阶段。该 target 和两个内部 checksum/layout 脚本已删除；当前包装器及 workflow 使用纯 .NET `SHA256` 在完整 Publish 与 ZIP 创建后计算和复核最终资产，不再依赖 PowerShell 模块解析。
- GitHub Actions 手动运行只上传最终 ZIP；tag 运行上传同一个 ZIP 与外部 SHA-256 到 GitHub Release。workflow artifact 使用单文件直传，下载后不再额外套一层 ZIP。
- 先前 VS Release 发布中的多组 CS1061 均确认来自设计时 XAML 编译与真实 Build/Publish 共享 `XamlSaveStateFile.xml`，使旧 `*.g.cs` 被错误判定为最新；当前 XAML 与 ViewModel 不含这些失配绑定。项目在 `DesignTimeMarkupCompilationCT` 与 `MarkupCompilePass1/2` 的 target 边界分别选择独立的设计时/正式构建 saved-state 文件，保留增量编译且不再依赖人工删除 `obj`，也不添加只为兼容旧生成代码的假属性。

### 2026-08-09 Package / Unpackaged 调试产物切换

`Package` 与 `Unpackaged` Debug profile 共用 `TargetDir`。Package 模式在 `Properties/AIPromptManager.DebugLaunchProfile.targets` 中强制启用官方 `GenerateAppxPackageOnBuild=true`，因此从 Unpackaged 切换回 Package 时会重新生成输出目录中的 `AppxManifest.xml` 和 MSIX，不依赖另一个 profile 的残留 recipe；Debug MSIX 被定向到 `bin\<Platform>\<Configuration>\<TFM>\AppPackages\`，项目根目录不得生成 `AppPackages`。Unpackaged 仍使用 `WindowsPackageType=None` 且不生成 MSIX。VS 验证必须确认活动平台为 `Debug x64`，切换 profile 后等待对应构建完成；不能直接启动上一个 profile 的增量产物。

- 长期协作约束位于根目录 `AGENTS.md`。
- 多 Agent 配置位于 `.codex/`。
- 新功能与跨层变更必须先形成并批准 C# 契约。
- `*.csproj`、`*.slnx`、`App.xaml*`、清单、发布设置、组合根和已批准契约属于共享集成区，由主 Agent 串行处理或明确授予独占权限。
- 重要产品、架构、接口或验证状态变化后更新本文档；产品文档不记录本机 MCP 端口、服务器版本或工具清单。
