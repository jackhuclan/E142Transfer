# 25 · STDF V4 格式详解与工程接入

> STDF（Standard Test Data Format）是 ATE 的**逐 die 测试记录流**，不是一张网格图。
> 本工程只取构图所需记录，收敛到 `NeutralWaferMap`；导出时反向展开为记录流。
> 实现见 `src/WaferMap/Import/Readers/StfMapReader.cs` 与 `src/WaferMap/Export/StfMapExportWriter.cs`。

---

## 1. 记录结构（二进制层）

每条记录固定 4 字节头 + 可变长体：

```
┌──────────────┬────────┬────────┬──────────────────────────┐
│ REC_LEN (U2) │ TYP(U1)│ SUB(U1)│ REC_LEN 字节的记录体      │
└──────────────┴────────┴────────┴──────────────────────────┘
```

- **REC_LEN 不含 4 字节头**，小端；`REC_LEN=0` 或越界视为文件截断。
- 数值字段一律**小端**：U1/U2/U4、I2、B1（位域）。
- 字符串字段 `C*n`：**1 字节长度 + n 字节 ASCII**，长度上限 255。
- 不认识的记录（PTR/FTR/HBR/SBR/WCR…）按 REC_LEN 直接跳过，不影响构图。

本工程消费的记录链：

| 顺序 | 记录 | TYP/SUB | 作用 |
|---|---|---|---|
| 1 | FAR | 0/10 | 文件头：MFF、VERS |
| 2 | MIR | 1/10 | 批次 / 产品 / Job 等测试元信息 |
| 3 | WIR | 2/10 | 晶圆 ID、site 信息 |
| 4 | PIR | 5/10 | 当前测试 head / site |
| 5… | PRR | 5/20 | **每颗已测 die 一条**：坐标、HARD_BIN、PASS/FAIL |
| 末 | MRR | 1/20 | 测试结束时间 |

---

## 2. 字段映射（STDF → 中性模型）

### 2.1 FAR / MIR / WIR / PIR / MRR

| STDF 字段 | 类型 | 中性模型落点 | 处理说明 |
|---|---|---|---|
| FAR.MFF / FAR.VERS | U1 / U1 | `Metadata["FarMff"]` / `["FarVersion"]` | VERS≠4 记 `STDF_FAR_VERSION`，仍按 V4 顺序解析 |
| MIR.LOT_ID | C*n | `LotId` + `Metadata["Mir.LotId"]` | 前 8 个 C*n 按 STDF 顺序命名 |
| MIR.PART_TYPE | C*n | `DeviceId` + `Metadata["Mir.PartType"]` | 样本为 `DEMO-STDF-01` |
| MIR.JOB_ID | C*n | `Metadata["Mir.JobId"]` | 第 3 个字符串 |
| MIR.JOB_REV / SBLOT_ID / OPERATOR_ID / PROC_ID / PROC_REV | C*n | `Metadata["Mir.JobRev"]` 等 | 超出 8 个的写 `Mir.Cn9…` |
| MIR.SETUP_T / START_T / STAT_NUM | U4/U4/U1 | `Metadata["MirSetupT"]` 等 | 原样保留为十进制字符串 |
| WIR.WAFER_ID | C*n | `SubstrateId` + `Metadata["Wir.WaferId"]` | 固定 6 字节之后的第一个 C*n |
| WIR.SITE_NUM / START_T | U1 / U4 | `Metadata["Wir.SiteNum"]` / `["Wir.StartT"]` | 样本布局：前 6 字节 |
| PIR.HEADER_NUM / SITE_NUM | U1/U1 | `Metadata["Pir.HeaderNum"]` / `["Pir.SiteNum"]` | — |
| MRR.FINISH_T | U4 | `Metadata["Mrr.FinishT"]` | — |

> 既有 `Analysis_STDFDATFile` 不读 MIR/WIR，因此校验报告里 LOT/DEVICE/WAFER 为空；
> 本读取器补齐这三项，便于导出 SINF/G85/E142 时回填。

### 2.2 PRR（核心）

| STDF 字段 | 类型 | 中性模型落点 | 处理说明 |
|---|---|---|---|
| HARD_BIN | U2（样本）/ U1（规范） | `NeutralDie.BinCode` + `NeutralBinDefinition.Code` | 原样十进制字符串；本写出器限制 1..65535 |
| SOFT_BIN | U2（样本）/ U1（规范） | `BinDefinition.Description` | 无独立软 bin 定义表时与 HARD_BIN 同值 |
| PART_FLG bit3 | B1 | `NeutralDie.Class` | 置位 → `Fail`；未置位按 PassBins 判定 |
| X_COORD / Y_COORD | I2 / I2 | 见 §3 坐标约定 | 1 基 → 0 基，整体按最小值平移 |
| PART_ID | C*n | `Metadata` 不保留 | 样本用 1 字节 `0x01` 占位，不具可读语义 |
| PART_TXT | C*n | `BinDefinition.Description` 的位号旁证 | 样本为 `"行-列"`，仅人工核对用 |
| NUM_TEST / TEST_T / REQUEST_ID / FAIL_BIN | U2/U4/U2/B1 | 不构图 | 跳过 |

**类别判定优先级**（不做"多数类即良品"的猜测）：

1. `PART_FLG bit3` 置位 → `Fail`；
2. 否则 `HARD_BIN ∈ PassBins` → `Pass`（默认 `PassBins = {1}`）；
3. 其余 → `Unknown` + 告警 `STDF_UNKNOWN_HARD_BIN`。厂内良品 bin 非 1 时必须显式传入。

### 2.3 PRR 的两种布局（结构判读，不靠扩展名）

| 布局 | 字段顺序（PART_ID 之后） | 谁在用 |
|---|---|---|
| **Legacy** | `PART_FLG → NUM_TEST(U2) → HARD_BIN(U2) → SOFT_BIN(U2) → X(I2) → Y(I2) → TEST_T(U4) → PART_TXT(C*n) → 尾字节` | 仓库样本、既有 `Analysis_STDFDATFile` |
| **StandardV4** | `REQUEST_ID(U2) → PART_FLG → NUM_TEST(U2) → RUN_START_T(U4) → TEST_T(U4) → X(I2) → Y(I2) → HARD_BIN(U1) → SOFT_BIN(U1) → PART_TXT(C*n) → FAIL_BIN` | 规范 STDF V4 |

判读方式：先按 Legacy 解析，再用"HARD_BIN 有效 + 坐标非零且 ≤100000 + PART_TXT 可打印 + 字节恰好消费完"作校验；
失败则回退 StandardV4。所用布局写入 `Metadata["PrrLayout"]`（`Legacy` / `StandardV4`）。

---

## 3. 坐标约定与单位 / 精度

- PRR 坐标单位是 **die 阵列序号**（不是 µm），样本为 **1 基**；STDF 规范允许负坐标。
- 读取器取所有 PRR 的 `minX/maxX/minY/maxY`，整体平移到 0 基：
  `列 = 原始列 - min列`，`行 = 原始行 - min行`；网格 = 跨度 + 1。
- 轴解释由 `StfCoordinateConvention` **显式选择**：

| 约定 | X_COORD | Y_COORD | 中性落点 | 适用 |
|---|---|---|---|---|
| `RowFirst`（默认） | 行 | 列 | `X=Y-minY`, `Y=X-minX` | 本仓库样本、既有 STDF 入口 `Point(X,Y)` |
| `ColumnFirst` | 列 | 行 | `X=X-minX`, `Y=Y-minY` | 按 STDF 字段名直译的程序 |

- **STDF 不携带 die 间距 / 晶圆直径 / flat 方位**：`StepSizeX/Y = 0`，`OriginLocation/AxisDirection`
  取中性默认值，并分别记 `STDF_NO_PITCH`、`STDF_ORIGIN_ASSUMED`。
  导出 SINF/G85/KLARF 等要求 pitch 的格式前必须从配方补齐。
- **空 Die**：STDF PRR 只列已测 die，读取器不合成 Null 位，记 `STDF_NO_EMPTY_DIES`。
  因此样本是 10×12 网格、96 颗 die（其余 24 格无记录），与"满阵列"格式（SINF/KLARF）不同。
- 时间戳（SETUP_T/START_T/FINISH_T）为 **Unix 秒（U4）**，原样保留字符串，不做本地时区转换。

---

## 4. 导出映射（中性模型 → STDF）

写出器按"当前图快照" `WaferMapExportData` 工作，记录顺序与读取器对称：

| 导出数据 | STDF 字段 | 约束 |
|---|---|---|
| `SubstrateId` | WIR.WAFER_ID | ASCII，C*n ≤ 255 |
| `LotId` / `DeviceId` | MIR.LOT_ID / PART_TYPE | 其余 6 个 C*n 写空 |
| `die.X / die.Y` | X_COORD / Y_COORD | 0 基 +1；按约定决定行列 |
| `die.BinCode` | HARD_BIN / SOFT_BIN | 必须 1..65535 十进制整数 |
| `die.Class == Fail` | PART_FLG bit3 | 其余类别不置位，仅靠 bin 码保留 |
| 行→列排序 | PRR 顺序 | 与样本生成顺序一致，便于逐字节比对 |

**边界校验（写盘前一次性完成，失败不留半成品）**

- 网格 `Columns/Rows` 必须为正；
- 每颗 die 坐标在 `0..Columns-1 / 0..Rows-1` 且无重复；
- bin 码可解析为 1..65535 的整数，否则抛 `NotSupportedException`（含所有非法码列表）；
- C*n 超过 255 字节截断；记录体超过 U16 上限抛 `NotSupportedException`。

**表达力限制**：Marked / Edge / Skip / Reference / Unknown 等非良非明确不良类别只能靠数值 bin 保留，
读回时若未置 FAIL 位且不在 PassBins 中会被判为 `Unknown`——需要精确类别时应导出 E142/G85。

---

## 5. 异常处理与告警码

| 类型 | 位置 | 行为 |
|---|---|---|
| `StfParseException` | 非 STDF 文件头 / 长度不足 | 抛出，信息含 "FAR" |
| `FileNotFoundException` | 路径不存在 | 抛出 |
| `UnsupportedWaferMapFormatException` | 自动识别无 Reader 认领 | 导入门面抛出 |
| `STDF_TRUNCATED` | 记录中途截断 | 保留已读 PRR，告警 |
| `STDF_NO_PRR` | 无可解析 PRR | 中性图为空，`IsWarning=false` |
| `STDF_INVALID_PRR` | 两种布局都判读失败 | 跳过该条 |
| `STDF_DUPLICATE_COORD` | 多条 PRR 同坐标 | 保留首条 |
| `STDF_UNKNOWN_HARD_BIN` | 未置 FAIL 且不在 PassBins | 判 `Unknown`，不猜良品 |
| `STDF_FAR_VERSION` / `STDF_MIR_SHORT` / `STDF_WIR_SHORT` | 头部异常 | 告警，尽量继续解析 |
| `STDF_NO_PITCH` / `STDF_ORIGIN_ASSUMED` / `STDF_NO_EMPTY_DIES` | 格式固有的表达力边界 | 常驻告警，防止下游误用 |

---

## 6. 调用接口

```csharp
using WaferMap.Export;
using WaferMap.Import;
using WaferMap.Import.Readers;
using WaferMap.Stf;

// ① 自动识别 + 导入门面（推荐：上位机只认这一条）
var map = new WaferMapImporter().ImportMap(@"E:\wafer-ws\Map图谱\...\23_STDF_Analysis_STDFDATFile.stdf");
Console.WriteLine($"{map.Layout.Columns}x{map.Layout.Rows} / die {map.Dies.Count} / 良品 {map.GoodDies.Count()}");
foreach (var issue in map.Issues) Console.WriteLine($"[{issue.Code}] {issue.Message}");

// ② 显式 Reader：厂内良品 bin=7、按字段名直译轴
var explicitMap = new StfMapReader(StfCoordinateConvention.ColumnFirst, passBins: [7]).Read(path);

// ③ 从内存字节解析（测试 / 上传流）
var fromMemory = new StfMapReader().Parse(byteBuffer);

// ④ 导出"当前图中展示的 die"（UI 标准路径）
var writer = WaferMapExportFormats.ByWaferMapFormat(WaferMapFormat.Stf)!;
writer.Write(exportData, @"out.stdf");

// ⑤ 从导入得到的中性模型直接导出（脚本 / 批处理）
StfMapExportWriter.WriteNeutral(map, @"out.stdf");
```

识别扩展名：`.stdf` / `.stf`（**内容嗅探优先**，扩展名错也不会误判）。
导出格式注册键：`Stf`；`WaferMapExportFormats.ByKey("Stf")` 与
`ByWaferMapFormat(WaferMapFormat.Stf)` 返回同一写出器。

---

## 7. 验证

- 单测：`tests/WaferMap.Tests/StfMapReaderTests.cs`（识别 / 字段映射 / 双布局 / 双轴约定 / 告警 / 截断 / 非法头）；
  `StfMapExportWriterTests.cs`（记录链 / 往返 / 边界校验 / **导出 PRR 与样本逐字节一致**）。
- 自检：`dotnet run --project tests/WaferMap.SelfTest -- <样本.stdf>` 会额外解析真实样本并核对
  10×12 / 96 die / 87 良 / 9 不良；不传路径则跳过，CI 不依赖仓库外文件。
- 参考样本：`E:\wafer-ws\Map图谱\新建文件夹\23_STDF_Analysis_STDFDATFile.stdf`
  （由 `_tools/gen_maps.py` 的 `gen_stdf()` 生成，记录布局与本文 §2.3 Legacy 一致）。
