# 28 · 东京电子 TEL P8 V1（RMP）图谱格式详解与工程接入

> 本文记录 `03_TelV1_AnalysisSinf2_AnalysisTelSinfDATFile_v1.RMP` 样本的字节级逆向结论、
> 字段映射、单位/精度处理、异常处理与调用接口，对应实现
> `WaferMap.Import.Readers.TelV1MapReader` 与 `WaferMap.Export.TelV1MapExportWriter`。
> 逆向依据除真实样本外，还包括产线参考工程 `AnalysisFile.AnalysisTelSinfDATFile(v1)`
> 与其 `GeTelTestDice / ParityModeBin` 实现，二者口径一致。

---

## 1. 它是什么，不是什么

TEL P8 V1 图谱是东京电子（Tokyo Electron）P8 系列探针台导出的**私有二进制**晶圆测试结果文件，
现场扩展名为 `.RMP`（少数现场也可能落为 `.DAT`，识别靠内容不靠扩展名）。

**不要与同系列的 TelV0 或 TSK DAT 混淆**：

| 格式 | 头 | 行记录 | die 记录 | 识别依据 |
|---|---|---|---|---|
| TelV0 | ASCII `TEL-P8-V0-DEMO` + 空格填充 | u32 LE 起始列 + u8 die 数 | 2 字节 (bin, flag) | magic |
| **TelV1** | **u16 LE 行数（无 magic）** | **u32 LE 起始列 + u16 LE die 数** | **4 字节 Parity 位域 + u8 dieData** | 结构自洽 |
| TSK DAT | ASCII `OP` | — | 6 字节位域 | magic |

样本来自真实产线，解析得到的统计口径（10 行 × 12 列 / 96 die / 87 良 / 9 不良，每一颗缺陷的位置）
与仓库 `23_STDF_Analysis_STDFDATFile.stdf`、`10_AmkorEg_AnalyseEg.eg`、
`02_TelV0_*.DAT` 是**同一片晶圆**——四种格式交叉验证，说明下述解析口径正确。

---

## 2. 文件结构

文件 542 字节，由「2 字节文件头」+「10 条变长行记录」组成；无填充、无尾标记、无 CRC。

### 2.1 文件头（0x00–0x01）

| 偏移 | 长度 | 类型 | 样本值 | 含义 |
|---|---|---|---|---|
| 0x00 | 2 | u16 LE | `10` | 行数（`bytes[0] + bytes[1] * 256`） |

### 2.2 行记录（0x02 起）

```
[u32 LE 起始列(1基)] [u16 LE 本行 die 数] [die 数 × (4 字节 Parity 位域 + u8 dieData)]
```

- 行号没有显式字段：第 N 条记录即第 N 行（1 基），允许 die 数为 0 的空行。
- 每条行记录长度 = `6 + 5 × die 数`。
- 样本逐行头（起始列 / die 数）：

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

总长校验：`2 + 10×6 + 96×5 = 542` 字节，与样本完全一致。

### 2.3 die 记录（每颗 5 字节）

| 字节 | 类型 | 样本值 | 含义 |
|---|---|---|---|
| 0–3 | u32 LE | `02 00 00 00`（良）/ `04 00 00 00`（不良） | Parity 位域，四字节分别记作 data1..data4 |
| 4 | u8 | `0`（良）/ `1`（不良） | dieData：bit0=1 表示 Fail；209(0xD1) 为 Forbidden die |

**关键陷阱：bin 不是直接读第一个字节。** 参考实现中 `parity == 0` 分支先按字节取 bin
（会读到 2 或 4），但随后 `else` 分支会用 `ParityModeBin(data1..data4)` 覆盖——
产线文件把 data1 写成 `1 << bin`，因此 bin=1 对应 0x02、bin=2 对应 0x04。
按字节直读会得到整体偏移 1 的错误 bin。本实现统一按 `ParityModeBin` 口径解码。

### 2.4 网格推断

文件不声明列数，解析时这样推断（与参考实现一致）：

- `Rows` = 文件头行数（样本 10）；
- `Columns` = 所有行 die 数的最大值（样本 12）；
- `minFirstX`（X 基准列）= **die 数最宽那一行**的起始列（样本 1）；
- 每颗 die 的 `X = 起始列 - minFirstX + 行内偏移`，`Y = 记录序号 - 1`。

缺行/空行、非满行由上述公式自然左对齐；参考实现另有「起始列 < minFirstX 时 +256 回绕」的
1 字节兼容规则，本实现保留。三项推断结果通过
`Metadata["TelV1RowCount"] / ["TelV1MinFirstX"] / ["TelV1GridInferred"]` 标记，
调用方若有权威网格可在导入后覆盖 `map.Layout`。

> 注意：X 基准由「最宽行」反推是格式本身的局限。若导出的快照中最宽行不从第 1 列开始，
> 再导入时坐标会整体左移；`WriteNeutral` 通过保留 `TelV1MinFirstX` 缓解该问题，
> 但 UI 快照导出（无元数据）应遵循「最宽行从第 1 列起」的约定。

---

## 3. 字段映射到中性模型

| TelV1 字段 | 中性模型 | 处理规则 |
|---|---|---|
| 行记录序号 N | `NeutralDie.Y` | N−1（1 基 → 0 基） |
| 起始列 − minFirstX + 行内偏移 | `NeutralDie.X` | 0 基；空位不合成 die |
| Parity 位域 | `BinCode` | `ParityModeBin` 解码出的十进制 bin |
| bin = 1 | `Class=Pass` | 默认口径，构造可覆盖 |
| bin = 2 | `Class=Fail` | 默认口径，构造可覆盖 |
| bin = 其他 | `Class=Unknown` | 原样保留 bin 码，记 `TELV1_UNKNOWN_BIN` |
| 4 字节 Parity 位域 | die 属性 `TelV1BinData` | u32 LE 十进制字符串，导出原样回写 |
| dieData 字节 | die 属性 `TelV1DieData` | u8 十进制字符串，不参与判级 |
| 行数 / X 基准 / 推断标记 | `Metadata[...]` | 原样保留 |

### 3.1 ParityModeBin 解码规则

`data1..data4` 是 Parity 位域的 4 个字节（LE 顺序）：第一颗取值为 2 的幂（1/2/4/…/128）的
字节决定 bin：

- data1 命中 → bin 0..7（样本 `data1=2` → bin 1，`data1=4` → bin 2）；
- data2 命中 → bin 8..15；data3 → 16..23；data4 → 24..31；
- 无命中 → bin 0（与参考实现默认一致），并记 `TELV1_UNKNOWN_PARITY` 告警。

### 3.2 数据类型与单位/精度

- 全部为整数（u16 / u32 / u8），**无浮点字段，不存在单位换算或精度损失**。
- 行数 u16 ≤ 65535；起始列 u32（有效 1..65535）；die 数 u16 ≤ 65535；
  起始列 + die 数 − 1 ≤ 65535。
- TelV1 **不携带** die 物理尺寸、step size、参考 die 或 Lot/Device/Wafer 信息；
  中性模型对应字段留空，需要时从 G85/SINF/E142 补齐。
- dieData 的 bit0 与 bin 判定在样本中恰好一致，但二者是独立字段：
  冲突时本实现以 bin 为准并记 `TELV1_FLAG_CLASS_MISMATCH`，绝不静默覆盖。

---

## 4. 导出规则

- **写前校验**：网格必须为正且 ≤65535；坐标须在网格内且不重复；
  每行列范围 `起始列..起始列+die数-1` 不得溢出 1..65535。校验全部通过后才落盘，
  不留半截损坏文件。
- **按行分组**：同 Y 的 die 按 X 排序，每行一条记录；空行写 6 字节头 + die 数 0。
- **bin 编码**：优先从 `TelV1BinData` 属性原样回读 4 字节位域；
  否则把 bin 码解析为 0..31 后写 `1 << bin`；非数值/越界则 Pass→1、其余→2，并回填 `issues`。
- **dieData 回写**：优先从 `TelV1DieData` 属性原样回读；否则按 `Pass ? 0 : 1` 推导，回填 `issues`。
- **起始列基准**：从 `Metadata["TelV1MinFirstX"]` 读取；无元数据时默认 1。
- **round-trip**：`WriteNeutral(Read(sample))` 与真实样本**逐字节一致**。

---

## 5. 异常与边界情况

解析器区分「结构性错误（抛异常）」与「解析告警（记 `Issues`）」两条路径。

### 5.1 抛 `TelV1ParseException`（不可继续）

| 情况 | 判定 |
|---|---|
| 长度 < 2 + 6 | 不足最小文件头 + 行头 |
| 行数为 0 | 文件头 u16 LE = 0 |
| 某行剩余 < 6 字节 | 行头被截断 |
| 起始列 < 1 或 > 65535 | 起始列越界 |
| 起始列 + die 数 − 1 > 65535 | 列范围溢出 |
| 声明 die 数所需 5 字节 > 剩余字节 | die 记录被截断 |
| 所有行 die 数均为 0 | 空数据 |
| 换算 X 越出推断网格 | 起始列与最宽行不一致 |
| 同一坐标由多条记录写入 | 坐标重复（防御性校验） |

### 5.2 记 `ImportIssue`（可继续）

| Code | 情况 |
|---|---|
| `TELV1_TRAILING_BYTES` | 行记录区尾部有残留字节 |
| `TELV1_UNKNOWN_PARITY` | 4 字节位域无 2 的幂模式，按 bin 0 处理 |
| `TELV1_UNKNOWN_BIN` | bin 不在 Pass/Fail 映射，按 Unknown 保留 |
| `TELV1_FORBIDDEN_DIE` | dieData = 209，已原样保留，需人工复核 |
| `TELV1_FLAG_CLASS_MISMATCH` | dieData bit0 与 bin 类别冲突，以 bin 为准 |

导出侧对非法网格/坐标/起始列基准抛 `ArgumentOutOfRangeException` / `ArgumentException`，
对属性缺失的降级记入 `issues`；不抛异常即保证文件完整写出。

---

## 6. 调用接口

### 6.1 读取（自动识别）

```csharp
using WaferMap.Import;

var importer = new WaferMapImporter();
var outcome = importer.Import(@"E:\wafer-ws\Map图谱\新建文件夹\03_TelV1_AnalysisSinf2_AnalysisTelSinfDATFile_v1.RMP");
// outcome.Format == WaferMapFormat.TelV1
var map = outcome.Map;
Console.WriteLine($"{map.Layout.Columns}×{map.Layout.Rows} · die {map.Dies.Count} · 良 {map.GoodDies.Count()}");
Console.WriteLine($"X 基准：{map.Metadata["TelV1MinFirstX"]}");
```

### 6.2 读取（直接构造，可覆盖 bin 口径）

```csharp
using WaferMap.Import.Readers;

var reader = new TelV1MapReader(passBin: 1, failBin: 2); // 厂内良品 bin 不是 1 时在这里改
var map = reader.Read(path);
var parsed = reader.Parse(File.ReadAllBytes(path), sourcePath: path); // 内存字节入口
int bin = TelV1MapReader.DecodeBin(0x04); // → 2（ParityModeBin 口径）
uint word = TelV1MapReader.EncodeBinData(2); // → 0x04
```

### 6.3 导出（从当前图 / 从导入模型）

```csharp
using WaferMap.Export;

// UI 快照：当前图中展示的 die（bin/dieData 按规则推导，明细回填 issues）
var issues = new List<string>();
new TelV1MapExportWriter().Write(exportData, outPath, issues);

// 导入模型：保留 X 基准、Parity 位域与 dieData，round-trip 逐字节一致
TelV1MapExportWriter.WriteNeutral(map, outPath);
```

`IWaferMapExportWriter` 元数据：`Key="TelV1"`、`FileExtension=".rmp"`、
`DisplayName="TEL V1 图谱（RMP 二进制）"`。界面导出下拉由 `WaferMapExportFormats`
统一生成，已注册 TelV1。

---

## 7. 验证结论

- 新增 45 个 xunit 用例（识别、同构字段映射、ParityModeBin 解码、属性保留、网格推断、
  bin 口径覆盖、异常与告警、round-trip、导出降级与写前校验），`dotnet test` 全绿（318/318）。
- `WriteNeutral(Read(sample))` 与真实样本**逐字节一致**。
- SelfTest 支持第 4 个可选真实样本参数：
  `dotnet run --project tests/WaferMap.SelfTest -- <stdf> [eg] [telv0.dat] [telv1.rmp]`，
  同时校验解析、导出逐字节一致与再导入闭环。
  注意：`dotnet run` 传多参数时不要加 `--nologo`，否则参数会错位。
- 真实样本解析结果：10×12 / 96 die / 87 良 / 9 不良，
  与 STDF、EG、TelV0 样本同源交叉验证。
