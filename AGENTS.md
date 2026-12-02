# AGENTS.md · 仓库组织规范

> 本文件是**项目结构与文件归属的唯一规范**，面向在本仓库工作的开发者与 AI 代理。
> 新增项目、新增文件、调整解决方案分层前先读本文件；与 README（面向使用者）分工不同：
> README 讲"怎么构建与使用"，本文件讲"东西放在哪里、为什么"。

---

## 1. 顶层布局

```
WaferMap\  （仓库即项目名：多格式晶圆图工具箱）
├─ WaferMap.slnx         解决方案（唯一入口）
├─ .editorconfig             代码风格（解决方案级）
├─ Directory.Build.props     全解决方案共享元数据：版本单点、语言基线、Deterministic
├─ Directory.Packages.props  中央包管理（CPM）：所有 PackageReference 的版本在此
├─ nuget.config              包源配置（覆盖本机多源，消除 NU1507）
├─ .gitignore
├─ README.md                 使用说明（构建/运行/功能）
├─ AGENTS.md                 本文件：组织规范
├─ src/                      源码项目（可交付产物）
├─ tests/                    测试项目（不发布）
├─ tools/                    工具项目（现场/验收用，不随主程序发布）
├─ assets/                   运行时会被程序加载的文件（示例 map 等）
└─ docs/                     知识文档（点墨 → bin 编码 → E142 → 格式详解 → 工程实现）
```

**Solution Items = 解决方案级文件**，指"不属于任何单个项目、但整个解决方案共享"的文件。
它们必须留在仓库根目录（MSBuild 的 `Directory.Build.props` / `Directory.Packages.props`
只在目录树向上查找时才生效，挪走即失效），在 Visual Studio 中通过 `Solution Items` 文件夹集中呈现。

---

## 2. `src/` 的分层与归属规则

依赖方向严格单向。应用层已按功能拆成两个**互不引用**的独立入口，公共逻辑下沉到 `Shell`：

```
WaferMapStudio.App（图谱解析入口）
   ├─► WaferMapStudio.Rendering ─► WaferMapStudio.Core ─► WaferMap
   ├─► WaferMapStudio.ViewModel ─► WaferMapStudio.Core
   │        └─► WaferMapStudio.Motion（硬件契约层 + Interpolation 插补算法库）
   └─► WaferMapStudio.Shell ─► WaferMapStudio.ViewModel

WaferMapStudio.InterpolationApp（插补算法入口）
   ├─► WaferMapStudio.ViewModel ─► WaferMapStudio.Motion（Interpolation）
   └─► WaferMapStudio.Shell ─► WaferMapStudio.ViewModel
```

`Shell` 只提供跨入口共用、与具体功能无关的宿主能力（主题、文件对话框、Host 生命周期），
不得引用任一入口，也不得承载图谱解析或插补的业务逻辑。

| 项目 | 目标框架 | 职责 | 禁止 |
|---|---|---|---|
| `WaferMap` | `net10.0` | 解析库：E142/G85/SINF/CSV Reader → 中性模型 `NeutralWaferMap`、TransferMap 解析/生成、坐标归一化；`Import/Export` 导出格式 Writer 与注册表 | 引用任何 UI/Windows 类型 |
| `WaferMapStudio.Core` | `net10.0` | 视觉契约（`DieVisual`/`WaferMapVisual`）、`NeutralWaferMap → 视觉模型` 映射器、当前图中 die → 导出统计的映射器（`Visuals/WaferMapExportDataFactory`）、BinCode→颜色调色板与图例、视口缩放/平移几何（`Interaction/ViewportZoom`）、按 die 步距等比的网格几何（`Visuals/GridMetrics`） | 引用任何 UI/Windows 类型 |
| `WaferMapStudio.Motion` | `net10.0` | 运动控制纯契约层（连接 / 轴 / PEG / IPC）+ 插补算法库（`Interpolation` 子命名空间：直线/圆弧/螺旋/样条插补、梯形与七段 S 曲线、前瞻拐角限速、三环 PID；类型命名须避开根层硬件类型，如 `FeedProfile` vs `MotionProfile`） | 引用任何 UI/Windows 类型；引用 App/ViewModel |
| `WaferMapStudio.ViewModel` | `net10.0` | 文档/浏览器视图模型、加载与切换编排、解析信息与错误日志 | 引用 `WindowsBase`/WPF（须可跨平台单测）；弹文件对话框（走 `IFileDialogService`） |
| `WaferMapStudio.Rendering` | `net10.0-windows` | 可复用 `WaferMapView` 控件：Canvas 绘制、Viewbox 自适应、按 pitch 等比格宽/格高、滚轮缩放/拖动平移、点选、图例浮层 | 引用 App 或 ViewModel；持有业务状态；自行推导网格几何 |
| `WaferMapStudio.Shell` | `net10.0-windows` | 跨入口共享模块：亮色主题 `Themes/Light.xaml`、`FileDialogService`、Host 生命周期 `StudioHost`、共享 DI `AddStudioShell` | 引用任一入口；承载图谱解析/插补业务逻辑 |
| `WaferMapStudio.App` | `net10.0-windows` (WinExe) | **图谱解析入口**：Host+DI 组装、图谱解析主窗口、浏览器 VM 编排；复用 `Shell` 主题与文件对话框 | 引用 `InterpolationApp`；承载插补逻辑；承载可复用的领域逻辑（应下沉到 Core/ViewModel） |
| `WaferMapStudio.InterpolationApp` | `net10.0-windows` (WinExe) | **插补算法入口**：独立 Host 装配、插补主窗口与 `InterpolationView`（轨迹绘制）、插补 VM 编排 | 引用 `App`（图谱解析入口）；引用 `Rendering`/`Core`；承载解析逻辑 |

**归属判定顺序**（新代码放哪里）：
1. 与文件格式/解析/导出写出相关（新增 Reader、导出 Writer、统计格式）→ `WaferMap` 的 `Import/`（`Import/Export/`）；
2. NeutralWaferMap → 视觉模型 / 颜色 / 图例，以及当前图中 die → 导出统计的纯数据规则 → `WaferMapStudio.Core`；
2.5 插补 / 时间律 / 伺服控制等运动控制算法 → `WaferMapStudio.Motion.Interpolation`；
3. 与 WPF 视觉对象相关、可被其他上位机复用 → `WaferMapStudio.Rendering`；
4. 只服务界面的状态编排 → `WaferMapStudio.ViewModel`（仅当必须依赖 WPF 类型时才允许留在 App）；
5. 文件对话框、主题、Host 装配等跨入口共享的宿主能力 → 接口在 `ViewModel/Services`，实现放 `Shell`；
6. 只服务单一入口的界面与 VM → 放对应入口（`App` = 图谱解析，`InterpolationApp` = 插补），不得放到另一个入口；
7. 只在验收/运维时运行 → `tools/`。

---

## 3. `tests/`、`tools/` 与 `assets/`

### tests/
- 自检程序 `WaferMap.SelfTest`（运行即打印全部 OK，覆盖解析闭环、导入链路与图谱导出）；
- xunit 工程命名 `WaferMapStudio.<被测层>.Tests`，一个被测项目对应一个测试工程；
- 测试工程不得被 `src/` 引用；测试数据写到 `Path.GetTempPath()` 并在用例结束清理。

### tools/
- `WaferMap.RealSampleCheck`：对真实晶圆图文件做端到端解析报告（现场验收用）；
- 工具可引用 `src/`，但 `src/` 不得引用 `tools/`。

### assets/
- 只放**运行时会被程序加载**的文件（当前为 `sample-maps/` 示例晶圆图）；
  文档、临时输出不入内；大型真实产线数据不入 Git。

---

## 4. Visual Studio 解决方案分层

解决方案必须与磁盘结构一致，分组名固定 `Solution Items` / `src` / `tests` / `tools`，
不允许项目平铺在根。新增项目必须同时改两处：磁盘目录 + `WaferMap.slnx` 对应分组；
漏改 slnx 会导致 CI 不编译该项目。

---

## 5. 新增文件/项目的检查清单

- [ ] 位置符合 §2 的归属规则，命名符合 `WaferMapStudio.<层>[.<子域>]` 或解析库既有命名；
- [ ] 目标框架与所在层一致（解析库/Core/ViewModel 为 `net10.0`，渲染/App 为 `net10.0-windows`）；
- [ ] 依赖方向符合 §2 的单向图，没有反向引用；
- [ ] `WaferMap.slnx` 已加入对应分组；
- [ ] 有对应测试（解析库/Core/ViewModel 强制）；
- [ ] `dotnet build WaferMap.slnx -c Release` 0 警告 0 错误、
      `dotnet test WaferMap.slnx` 全绿、`dotnet run --project tests/WaferMap.SelfTest` 全 OK；
- [ ] 文档/报告与代码同批提交，版本号只改 `Directory.Build.props` 一处；
- [ ] 提交信息用中文 Conventional Commits，尾注版本号（如 `feat(app): … (0.2.0)`）。

---

## 6. 代码风格要点（与 .editorconfig 对应）

- file-scoped namespace；私有/静态字段 `_camelCase`；常量 PascalCase；
- `var` 仅在类型明显时使用；表达式体、switch 表达式优先；
- XML 文档注释用中文，说明"为什么"而非重复"是什么"；
- ViewModels 用 CommunityToolkit.Mvvm（`ObservableObject` + `[ObservableProperty]`）；
- DI 注册集中在各入口的 `AppServices.cs`（图谱解析 / 插补各一份）+ `Shell/ShellServices.cs`（共享宿主能力），均为单一事实来源；

## 7. 开发流程：验证、提交与推送

每个方案必须按"实现 → 验证 → 提交 → 推送"的闭环处理：

- **提交/推送的前提是方案已完整实现且全部验证通过**。验证至少包含 §5 检查清单中的 Release 构建、`dotnet test` 全绿和 `WaferMap.SelfTest` 全 OK（如涉及 UI/真实样本，还应完成对应人工或端到端验收）。
- 提交信息用一句简洁的中文描述本次完成的功能或修复内容，并遵循 §5 的中文 Conventional Commits 与版本号尾注约定，例如 `fix(import): 修正 G85 坐标偏移 (0.2.1)`。不得使用 `WIP`、`临时提交` 等表示未完成的提交信息。

### 7.1 每次任务的提交与推送纪律

每次完成编码、修改文件或配置调整的任务后，必须按以下顺序处理，不做即视为任务未收尾：

1. **检查工作区变更**：先 `git status` 查看当前改动，确认哪些是本任务产生、哪些是无关或历史遗留。
2. **仅暂存相关改动**：只 `git add` 与本任务相关的文件，不要把无关文件或不同任务的改动混进本次提交；一次提交只包含一个完整任务。
3. **生成简洁明确的提交信息并提交**：遵循上述中文 Conventional Commits 与版本号尾注约定，用一句话说明本次改了什么。
4. **推送到已配置的远程仓库**：`git push` 到当前分支对应的远端，并确认推送结果。

### 7.2 停止条件（先说明原因，不强行操作）

遇到以下任一情况，**先向用户说明原因并停止**，不要继续提交或推送，等待用户处理或指示：

- **没有变更**：`git status` 为空，无可提交内容。
- **测试失败**：`dotnet test` 未全绿或任一验证项未通过（应保留改动、先修复并重新验证）。
- **存在冲突**：本地与远端不一致、合并/变基冲突，或提交信息/暂存区状态异常。
- **推送失败**：远端拒绝、无权限、网络失败或上游已前进等。

**禁止**在任何上述情形下使用 `--force`、`--no-verify`、`--allow-empty` 等强制手段提交或推送；应如实报告原因，由用户决定后续处理。若方案未完成或任一验证项未通过，不要提交，也不要推送；应先修复问题并重新验证，直到满足提交条件。

---

## 8. 与既有文档的关系

| 文档 | 关系 |
|---|---|
| `README.md` | 使用者视角：构建、运行、功能 |
| `docs/README.md` 及 `docs/01–12` | 晶圆图领域知识库（点墨、bin 编码、E142/G85/SINF/KLARF、KGD 追溯），概念与格式规范；本文件管"放哪里" |
