# AIPromptManager

AIPromptManager 是面向 AI 短视频制作人员的 Windows 桌面提示词与项目工作流管理工具。

## 分发方式

- 主分发：经过正式签名和安装验证的 MSIX。
- 备用分发：portable ZIP，适用于免安装或无法使用 MSIX 的环境。
- 未签名或仅用于本机测试的 MSIX 不作为正式下载资产；正式签名渠道与 Publisher 必须在发布前明确配置和验证。

## 运行 portable 版本

1. 完整解压发布 ZIP，不要只复制其中的 `AIPromptManager.exe`。
2. 双击发布目录中的 `AIPromptManager.exe` 启动应用。
3. 保留同目录下完整的 `runtime/`；根目录 EXE 是轻量 x64 启动器，实际 WinUI 3 应用及其自包含运行时都在该目录中，不要移动、重命名或只复制其中一部分。

portable ZIP 的发行内容根固定为以下 5 项；首次运行后按需创建的 `Project/` 属于用户数据，不属于发行包：

```text
AIPromptManager.exe
README.md
LICENSE.txt
SHA256SUMS.txt
runtime/
```

## 本地构建与打包

需要 Visual Studio 2022/2026、.NET 8 SDK、Windows App SDK 工作负载，以及可构建 x64 薄启动器的“使用 C++ 的桌面开发”工作负载（v143 工具集）。

Visual Studio 的 `win-x64` 文件夹发布 profile 会先生成微软 SDK 标准的 unpackaged、self-contained 应用，再构建根目录薄启动器，并把最终干净目录写入 `bin\AIPromptManager-win-x64\publish\`。`win-x86` 和 `win-arm64` profile 继续保留原有发布能力，但尚未接入该结构化启动器布局。正式 x64 portable ZIP 通过同一 profile 的封装脚本生成：

```powershell
dotnet restore .\AIPromptManager.csproj -r win-x64
.\scripts\Publish-Portable.ps1 -NoRestore
```

脚本会通过 Visual Studio MSBuild 调用同一个 `win-x64` profile，并在 `artifacts` 下生成版本化 ZIP、外部 SHA-256 文件和 layout v3 包元数据。`runtime/` 原样保留 SDK 发布出的 EXE、WinUI 资源、Windows App SDK 与 .NET 8 x64 自包含依赖；根启动器只负责创建该标准应用进程并立即退出。默认未打包项目数据位于发布根的 `Project/`，不进入 ZIP，更新时应保留。

## 源码结构

解决方案包含一个 WinUI 3 托管主项目和一个 portable-only x64 原生薄启动器项目；业务源码按职责使用真实物理目录组织：

```text
Application/
  Agents/                 Agent 用例与公开契约
  Projects/               项目中心用例与 DTO
  Providers/              供应商应用服务与内置目录
  Workbench/              工作台契约、服务与业务校验
Infrastructure/
  ApplicationStorage/     应用数据位置、迁移与路径安全
  ProjectPersistence/     schema v1-v6、JSON 与参考图片附件
  Providers/              提供商运行时客户端与安全存储
Presentation/
  Shell/                  主窗口与设置窗口
  Settings/               设置页、编辑器与验证呈现
  Workbench/              工作台 XAML、交互与 ViewModel
  Shared/                 跨页面表现层基础设施
AppHost/
  AppHost.vcxproj         根目录薄启动器（CreateProcessW 启动 runtime 应用）
```

业务 namespace 和持久化格式没有因为目录整理而改变；目录调整只用于明确职责边界并改善 Solution Explorer 可读性。

## 版本与数据

- 当前版本：`1.2.0`
- 备用 portable 资产：`AIPromptManager-1.2.0-win-x64-portable.zip`
- 未选择自定义位置时，portable 项目数据位于发布根的 `Project/`；项目与供应商配置可通过应用内“项目与存储”迁移到自定义位置。运行时数据不得打入 ZIP 或提交仓库。
