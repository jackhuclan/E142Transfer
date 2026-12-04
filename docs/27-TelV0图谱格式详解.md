# 27 · 东京电子 TEL P8 V0 图谱格式详解与工程接入

> 本文记录 `02_TelV0_AnalysisSinf1_AnalysisTelSinfDATFile_v0.DAT` 样本的字节级逆向结论、
> 字段映射、单位/精度处理、异常处理与调用接口，对应实现
> `WaferMap.Import.Readers.TelV0MapReader` 与 `WaferMap.Export.TelV0MapExportWriter`。

---

## 1. 它是什么，不是什么

TEL P8 V0 图谱是东京电子（Tokyo Electron）P8 系列探针台导出的**私有二进制**晶圆测试结果文件，
现场常见扩展名为 `.dat`。

**不要与 TSK DAT 混淆**：项目里已有的 TSK DAT（`TskDatReader`）以 ASCII `OP` 签名开头、
6 字节逐 die 记录；本文格式以 ASCII `TEL-P8-V0-DEMO` + 单个换行开头，是彻底不同的布局。
两者虽同为 `.dat`，但 magic 完全不同，自动识别器不会互相抢占。

样本来自真实产线，逆向得到的统计口径（10 行 × 12 列 / 96 die / 87 良 / 9 不良，
每一颗缺陷的位置）与仓库 `10_AmkorEg_AnalyseEg.eg`、`23_STDF_Analysis_STDFDATFile.stdf`
是**同一片晶圆**——三种格式的交叉验证，强烈说明下述解析口径正确。

---

## 2. 文件结构

文件 308 字节，由「定长头 66 字节」+「逐行变长记录」组成。

### 2.1 文件头（0x00–0x41，共 0x42 = 66 字节）

| 偏移 | 长度 | 类型 | 样本值 | 含义 |
|---|---|---|---|---|
| 0x00 | 14 | ASCII | `TEL-P8-V0-DEMO` | Magic / 版本标识 |
| 0x0E | 0x2F | 空格 `0x20` | — | 填充 |
| **0x3D** | 1 | u8 | `0x0A` | 换行（头的定界符） |
| 0x3E | 4 | 空格 `0x20` | — | 尾随填充 |

头部除 magic 与换行外全为空格，**没有** Rows/Columns/die 数等任何网格字段——这是与 EG
格式的本质差异。整个 66 字节头原样保存到 `Metadata["TelV0RawHeader"]`（十六进制串），
导出时回写，保证 round-trip 逐字节一致。

### 2.2 逐行记录（0x42 起）

记录区为**小端 u32 + 小端 u8 + 逐 die 字节对**，无尾标记：

```
[u32 LE 起始列(1基)] [u8 本行 die 数] [die 数 × (u8 bin, u8 flag)]
```

- **行号没有显式字段**：第 N 条记录即第 N 行（1 基）。这意味着一行只能有一段连续 die
  （样本即如此）；若某行没有 die 则整行不写记录。
- 每条记录长度 = `5 + 2 × die 数`。样本最后一条记录自然结束于文件末尾，无额外尾标记。
- bin 为单字节无符号数，样本中取值 1（Pass）与 2（Fail）。
- flag 为紧跟 bin 的第二个字节，样本中取值 0（对应 bin=1）与 1（对应 bin=2）。

样本逐行记录（起始列 / die 数 / 缺陷列偏移）：

| 行 | 起始列 | die 数 | 缺陷位置（行内 0 基） |
|---|---|---|---|
| 1 | 4 | 6 | — |
| 2 | 3 | 8 | 2 |
| 3 | 2 | 10 | 5, 6 |
| 4 | 1 | 12 | — |
| 5 | 1 | 12 | 3, 8 |
| 6 | 1 | 12 | 2 |
| 7 | 1 | 12 | 6 |
| 8 | 2 | 10 | 4 |
| 9 | 3 | 8 | 2 |
| 10 | 4 | 6 | — |

### 2.3 网格推断

文件不声明网格，解析时这样推断：

- `Rows` = 记录条数（样本 10）；
- `Columns` = 所有记录 `max(起始列 + die 数 - 1)`（样本 12）。

推断结果通过 `Metadata["TelV0GridInferred"]="true"` 标记。若调用方有权威网格（来自配方或
上游 Lot 信息），可在导入后覆盖 `map.Layout`——读取器不强加推断值。

---

## 3. 字段映射到中性模型

| TelV0 字段 | 中性模型 | 处理规则 |
|---|---|---|
| 记录序号 N | `NeutralDie.Y` | N−1（1 基 → 0 基） |
| 起始列 + 行内偏移 | `NeutralDie.X` | 起始列−1 + 偏移（1 基 → 0 基） |
| bin = 1 | `BinCode="1"`, `Class=Pass` | 默认口径，构造可覆盖 |
| bin = 2 | `BinCode="2"`, `Class=Fail` | 默认口径，构造可覆盖 |
| bin = 其他 | `BinCode="<数值>"`, `Class=Unknown` | **不猜成良品/不良**，同时记 `TELV0_UNKNOWN_BIN` 告警 |
| flag | die 属性 `TelV0Flag` | 原样保留为字符串，**不参与类别判定** |
| 完整文件头 | `Metadata["TelV0RawHeader"]` | 原样保留，导出回写 |
| Magic / 推断标记 | `Metadata["TelV0Magic"]` / `["TelV0GridInferred"]` | 原样保留 |

### 3.1 数据类型与单位/精度

- 所有网格量均为**整数**（u32 / u8），无浮点字段，**不存在单位换算或精度损失**。
- 起始列为小端 u32（范围 1..65535），die 数与 bin/flag 均为 u8。
- 坐标转换为纯整数减一，无舍入。
- TelV0 **不携带** die 物理尺寸、step size 或参考 die；中性模型对应字段留空，
  若需物理尺寸须从其他格式（G85/SINF/E142）补齐。
- flag 的确切语义未确证——样本中恰为 `bin==1 ? 0 : 1`，看似良/不良标志。实现**不猜测**，
  仅原样保存并在导出时回写，保证数据不丢失。

---

## 4. 导出规则

- **bin 映射（数字码优先，否则降级）**：
  - bin 码可解析为 `0..255` 的十进制数 → 原样写入单字节；
  - 否则 Pass→1、其余（含 Unknown/Marked/Skip/空 bin）→2，降级时不额外告警（与其他
    二进制格式口径一致）。
- **flag 回写**：
  - 从 `NeutralWaferMap` 导出（`WriteNeutral`）→ 从 die 属性 `TelV0Flag` 原样回读，
    round-trip 逐字节一致；
  - 从 UI 快照导出（`Write(data, path, issues)`）→ 快照无 flag 属性，按
    `bin==1 ? 0 : 1` 推导，并把每颗 die 的推导明细回填到 `issues`。
- **空位不写**：TelV0 只列已测 die，当前图中的 Null 空位不进入记录。
- **按行分组**：同一 Y 的 die 按 X 排序后写成一条连续段记录，行号 = 组序（1 基）；
  行内空缺不补空 die。
- **头部**：构造时传入 `TelV0RawHeader` 则整体回写；否则生成干净头（magic + 空格 +
  `0x3D` 换行 + 尾随空格），与样本布局逐字节同构。
- **写前校验**：网格必须为正且 ≤65535；坐标必须在 `0..Columns-1 × 0..Rows-1` 内且不重复。
  校验全部通过后才落盘，避免留下半截损坏文件。

---

## 5. 异常与边界情况

解析器区分「结构性错误（抛异常）」与「解析告警（记 `Issues`）」两条路径。

### 5.1 抛 `TelV0ParseException`（不可继续）

| 情况 | 判定 |
|---|---|
| 长度 < 66 + 5 | 不足最小头部 + 记录头 |
| 前 14 字节非 `TEL-P8-V0-DEMO` | Magic 不匹配 |
| 偏移 0x3D 非 `0x0A` | 头部换行缺失 |
| 起始列 < 1 或 > 65535 | 起始列越界 |
| 起始列 + die 数 − 1 > 65535 | 列范围溢出 |
| 声明 die 数所需字节 > 剩余字节 | 记录被截断 |
| 记录条数 > 65535 | 行数溢出 |
| 无任何记录 | 空数据 |
| 同一坐标由多条记录写入 | 坐标重复（结构上的防御性校验） |

### 5.2 记 `ImportIssue`（可继续）

| Code | 情况 |
|---|---|
| `TELV0_UNKNOWN_BIN` | bin 不在 Pass/Fail 映射，已按 Unknown 保留 |
| `TELV0_TRAILING_BYTES` | 尾部残留不足一条完整记录头 |

导出侧对非法网格/坐标抛 `ArgumentOutOfRangeException` / `ArgumentException`，
对 flag 推导记入 `issues`；不抛异常即保证文件完整写出。

---

## 6. 调用接口

### 6.1 读取（自动识别）

```csharp
using WaferMap.Import;

var importer = new WaferMapImporter();
var outcome = importer.Import(@"E:\wafer-ws\Map图谱\新建文件夹\02_TelV0_AnalysisSinf1_AnalysisTelSinfDATFile_v0.DAT");
// outcome.Format == WaferMapFormat.TelV0
var map = outcome.Map;
Console.WriteLine($"{map.Layout.Columns}×{map.Layout.Rows} · die {map.Dies.Count} · 良 {map.GoodDies.Count()}");
Console.WriteLine($"网格为推断值：{map.Metadata["TelV0GridInferred"]}");
Console.WriteLine($"原始头：{map.Metadata["TelV0RawHeader"]}");
```

### 6.2 读取（直接构造，可覆盖 bin 口径）

```csharp
using WaferMap.Import.Readers;

var reader = new TelV0MapReader(passBin: 1, failBin: 2); // 厂内良品 bin 不是 1 时在这里改
var map = reader.Read(path);
var parsed = reader.Parse(File.ReadAllBytes(path), sourcePath: path); // 内存字节入口
```

### 6.3 导出（从当前图 / 从导入模型）

```csharp
using WaferMap.Export;

// UI 快照：当前图中展示的 die（flag 按 bin 推导，明细回填 issues）
var issues = new List<string>();
new TelV0MapExportWriter().Write(exportData, outPath, issues);

// 导入模型：保留原始头部与每颗 die 的 flag，round-trip 逐字节一致
TelV0MapExportWriter.WriteNeutral(map, outPath);
```

`IWaferMapExportWriter` 元数据：`Key="TelV0"`、`FileExtension=".dat"`、
`DisplayName="TEL V0 图谱（二进制）"`。界面导出下拉由 `WaferMapExportFormats`
统一生成，已注册 TelV0。

> 注意：TelV0 与 TSK DAT 共用 `.dat` 扩展名。导出时以**所选格式**为准写盘，
> 用户输入的其他后缀会被强制改成 `.dat`；读取时靠 magic 区分两者，不依赖扩展名。

---

## 7. 验证结论

- 新增 39 个 xunit 用例（识别、同构字段映射、头部元数据保留、flag 属性、网格推断、
  bin 口径覆盖、多记录行号、bin/flag 降级、各类异常与告警、round-trip），`dotnet test` 全绿。
- `WriteNeutral(Read(sample))` 与真实样本**逐字节一致**。
- SelfTest 支持可选 TelV0 真实样本参数：
  `dotnet run --project tests/WaferMap.SelfTest -- <stdf> [eg] [telv0.dat]`，同时校验解析、
  导出逐字节一致与再导入闭环。
- 真实样本解析结果：10×12 / 96 die / 87 良 / 9 不良，与 EG、STDF 样本同源交叉验证。
