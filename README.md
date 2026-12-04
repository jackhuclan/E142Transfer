# WaferMap — 多格式晶圆图工具箱（解析库 + WaferMapStudio 查看器）

面向 PL 检测上位机的 .NET 10 工具箱：**WaferMap 解析库**把 E142 / G85 / SINF / CSV
等多格式晶圆图收敛为中性模型，**WaferMapStudio WPF 应用**在其上提供加载、切换、
渲染、明细与日志的完整 UI。分层规范见 [AGENTS.md](./AGENTS.md)，
领域知识库见 [docs/README.md](./docs/README.md)。
（插补算法演示入口已迁出为独立仓库 **InterpolationApp**，位于本仓库同级目录之外。）

## 功能总览

**解析库（src/WaferMap）**
- 多格式 Reader（自动识别 + 置信度打分）：SEMI E142（含 TransferMap 追溯段）、
  SEMI G85-1101（Amkor/Camtek OQA）、SINF（hex bin / BCEQU / 3-Digit / 1-based 修正）、
  TSK 探针台二进制 DAT（含配对 .XTR bin 表）、KLARF 缺陷清单（AOI，die 图无 bin 由缺陷聚合）、
  天通 Bump Bonder WM2、湖北三安 CSV 测试图谱（节点-属性：TEST/BIN/POLAR/量测列 + PosX/PosY，die 属性可配置保留）、
  CSV/XYBin、SEMI STDF V4 测试记录流（FAR/MIR/WIR/PIR/PRR/MRR，双 PRR 布局、双坐标约定）、
  Amkor 私有二进制 EG（定长头 + 逐行变长记录，混合字节序，未确证头部字段原样保留）、
  东京电子 TEL P8 V0 私有二进制 DAT（ASCII 头 + 逐行 (bin,flag) 记录，网格由数据推断，flag 原样保留）、
  东京电子 TEL P8 V1 私有二进制 RMP（u16 行数 + 逐行 6 字节头 + 5 字节/die，
  Parity 位域按 ParityModeBin 解码、dieData 原样保留，round-trip 逐字节一致）；
- 中性模型 `NeutralWaferMap`（die 阵列 + BinCode 定义表 + Transfer + 缺陷明细 `NeutralDefect` + 解析告警）；
- E142 TransferMap 解析/生成、坐标归一化、3D 堆叠反查；
- CSV 写出适配器与导入门面 `WaferMapImporter`。

**WaferMapStudio 应用（src/WaferMapStudio.*）**
图谱解析独立入口；共享主题（`WaferMapStudio.Shell`）与 Host 装配：

- **图谱解析入口**（`WaferMapStudio.App`）：加载 / 多文档切换 / 自动识别（解析错误进日志区，不静默吞错）；
  - 解析信息面板：格式、读取器、网格、**die 尺寸（宽 × 高 µm）**、**物理幅面（mm）**、有效 die / 良品 / 良率、类别分布、Substrate/Device；无步距的文件显示「—」而非伪造 0；
  - 「选中 die」栏三行完整信息：格位 + Bin + 类别 · 中心物理坐标（µm，相对网格原点）· die 宽高（µm）；
  - die 明细 DataGrid（虚拟化，含 物理X / 物理Y / die 尺寸 列）与解析/运行日志区；
  - **导出当前图谱**：工具条选择格式后保存，**内容与扩展名严格匹配所选格式**——
    E142（.xml）/ G85（.xml）/ SINF（.sinf）/ WM2（.wm2）/ CSV-XYBin（.csv）/ KLARF（.klarf，二值 Pass/Fail）/ TSK DAT（.dat，三态）/ STDF V4（.stdf，数值 bin + PASS/FAIL）/ Amkor EG（.eg，二进制，数值 bin 优先）/ TEL V0（.dat，二进制 bin+flag，round-trip 逐字节一致）/ TEL V1（.rmp，二进制 Parity 位域 + dieData，round-trip 逐字节一致），
    另附 Bin 统计 CSV 报告；每种图谱格式都产出可被对应 Reader 读回的真实文件，
    不是只改文件名后缀，也不固定用某一种默认格式（用户输入的错误后缀会被强制改成所选格式的后缀）。
    所有数量在导出时从**当前图中展示的 die 重新累计**（不取导入声明、缓存或固定配置），
    新增/删除/筛选/改过的 bin 同步反映；空图谱、无 bin、未知类别与导出失败均有明确提示。
- 共用：可复用 `WaferMapView` 控件：Canvas 逐格渲染 + Viewbox 自适应，BinCode → 颜色
  （同类别不同码 = 同色系不同深浅），参考 die 虚线高亮，点选双向绑定，颜色图例浮层；
- 网格按 die 步距等比绘制：两轴共用同一套「像素/µm」换算（`GridMetrics`），
  3600×1580 / 800×1170 这类非正方形 die 不会被画成正方形，φ200 晶圆仍是正圆；
  上游未给步距（CSV 等）时退化为正方形格子；
- 图上交互：滚轮缩放（以鼠标位置为中心，1.0 适应视口，上限 8×，换文件自动复位），
  放大后中键/右键拖动平移（左键始终用于点选 die）；

## 构建 / 运行 / 测试

```bash
dotnet build WaferMap.slnx -c Release          # 0 警告 0 错误
dotnet test WaferMap.slnx                       # xunit（5 个测试工程）
dotnet run --project tests/WaferMap.SelfTest    # 解析库自检（全部 OK）
dotnet run --project tests/WaferMap.SelfTest -- <样本.stdf> [样本.eg] [样本-telv0.dat] [样本-telv1.rmp]   # 附加真实样本验收（含 EG/TelV0/TelV1 round-trip）
dotnet run --project src/WaferMapStudio.App                 # 启动「图谱解析」入口
dotnet run --project tools/WaferMap.RealSampleCheck -- <wafer-map 文件路径>
```

依赖：.NET 10 SDK（Windows；WPF 项目）。示例数据：`assets/sample-maps/sample-xybin.csv`。

## 目录

```
src/WaferMap/                 解析库（Reader/Writer → NeutralWaferMap；Import/Export 导出适配器）
src/WaferMapStudio.Core/          视觉契约 + 映射器 + BinCode 调色板 + 当前图谱导出统计映射器
src/WaferMapStudio.Motion/        运动控制契约层 + 插补算法库（Interpolation）
src/WaferMapStudio.ViewModel/     浏览器/文档 VM、插补演示 VM、IFileDialogService 接口
src/WaferMapStudio.Rendering/     WaferMapView 可复用控件
src/WaferMapStudio.Shell/         共享模块：亮色主题（Themes/Light.xaml）、文件对话框、Host 生命周期
src/WaferMapStudio.App/           图谱解析独立入口（WinExe；插补算法入口已迁出为独立仓库 InterpolationApp）
tests/WaferMap.SelfTest/      解析库自检程序
tests/WaferMapStudio.*.Tests/     xunit 单测
tools/WaferMap.RealSampleCheck/      真实样本端到端验收工具
tools/WaferMap.MotionControlDemo/    插补 + PID 算法控制台示例
assets/sample-maps/               示例晶圆图
docs/                             领域知识库（点墨 → bin → E142 → 格式详解 → 工程实现）
```

依赖方向（单向）：
`App ─► Rendering ─► Core ─► WaferMap`，`App ─► ViewModel ─► Core`，`ViewModel ─► Motion（含插补算法库）`；
`App ─► Shell`，`Shell ─► ViewModel`（共享主题、文件对话框、Host 装配）。
插补算法演示入口为外部独立仓库 InterpolationApp（自包含算法库与主题，不依赖本仓库）。

## 解析库 Schema 依据（SEMI E142）

严格按 SEMI E142.1 XSD 建模，核心结构：

```
MapData
 ├─ Layouts / Layout (Dimension, StepSize, ProductId)
 ├─ Substrates / Substrate
 └─ SubstrateMaps / SubstrateMap (SubstrateType, SubstrateId, LayoutSpecifier,
 │                                 Orientation, OriginLocation, AxisDirection)
     └─ Overlay (MapName, MapVersion)
         ├─ BinCodeMap (BinType, NullBin, MapType) → BinDefinitions / BinCode
         ├─ DeviceIdMap
         ├─ DeviceDataMap
         └─ TransferMap (FromSubstrateType, FromSubstrateId, ...)
             └─ T (FX, FY, TX, TY, FID, TID)   ← 源坐标→目标坐标
```

- `FX/FY` = 源 die 阵列坐标；`TX/TY` = 目标 die 阵列坐标；`FID/TID` = 可选 die ID
- 目标载具由父 `SubstrateMap` 的 `SubstrateId` 决定；源载具由 `TransferMap/@FromSubstrateId` 决定

参考：SEMI E142.1-0225 / Critical Manufacturing 公开的 E142 XSD、Artwork 的 E142/SINF/G85 说明。

## 解析库要点

- **命名空间无关解析**：按 `LocalName` 匹配，兼容 V1005/V1016/V0225 各厂 URI；
- **XSD 默认值补齐**：OriginLocation、AxisDirection、Orientation、MapType 按规范默认处理；
- **3D 堆叠**：同一封装位可被多颗 die 指向，反查返回多条源 die；
- **G85 陷阱**：`BinQuality="None"`（Camtek Marked Bin）是有效但未判定的 die，
  绝不映射为 Null；`OriginLocation=2` = 左上（Micron TN0021）；
- **SINF 陷阱**：`BCEQU` 良品码缺省仅 `01`、`REFPX/REFPY` 为 1-based、
  未检测码 `@@`/`@@@` 两种方言均兼容；
- **坐标对齐防线**：map 与物理 die 的对齐靠 reference die + notch，解析告警
  （单位/方位/行序）一律进 `Issues`，不静默猜测。

- **STDF 陷阱**：PRR 只列已测 die（不补空位），HARD_BIN 必须是数值，
  PART_FLG bit3 才表示 FAIL；X_COORD/Y_COORD 的行先/列先必须显式约定，
  pitch 与晶圆方位文件中没有，必须靠告警提示外部补齐。

详细机制与工程决策见 [docs/](./docs/README.md)（25 篇主题文档）。

## 版本

单点维护于 [Directory.Build.props](./Directory.Build.props)（当前 0.7.0）。
