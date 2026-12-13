# SnapFind NTFS 索引引擎与中文拼音检索规格书

> 所属项目：`SnapFind.Engine`（纯 .NET 9，零 UI 依赖，完全兼容 NativeAOT）
> 核心目标：200 万文件内存占用 < 250 MB，NVMe 初扫 < 3 秒，增量实时同步，中文/拼音/路径检索 Top 150 < 10 ms

## 1. 核心内存数据结构（低内存 FRN 父子树）

为避免存储 200 万条完整路径导致内存暴涨（>1 GB），引擎按 NTFS 卷（`VolumeIndex`）独立管理，采用**紧凑结构体数组 + FRN 父子索引**，仅在命中 Top-N 返回给前端时按需回溯拼接完整路径。

```csharp
[Flags]
public enum EntryFlags : byte
{
    None = 0,
    IsDirectory = 1 << 0,
    IsDeleted = 1 << 1,          // 软删除标记，后台低频压缩回收
    HasCjk = 1 << 2,             // 文件名含汉字（决定是否查拼音表）
    IsHiddenOrSystem = 1 << 3
}

// 紧凑值类型节点（放在 List<FileNode> 或分块数组中，减少 GC 扫描开销）
public struct FileNode
{
    public ulong Frn;            // NTFS 64-bit File Reference Number（高 16 位为序列号）
    public ulong ParentFrn;      // 父目录 FRN
    public int ParentSlot;       // 预解析的父节点数组下标（-1 表示根或待解析），拼路径 O(depth) 无哈希查找
    public string Name;          // 原始文件名（不含路径）
    public string NameLower;     // 小写文件名（纯 ASCII 且无大写时直接复用 Name 引用省内存）
    public int PinyinSlot;       // 指向 PinyinPool 下标；无汉字时为 -1
    public EntryFlags Flags;
}
```

**关键索引映射与内存控制**：
- `Dictionary<ulong, int> _frnToSlot`：用于 USN 增量事件按 FRN 瞬间定位节点（O(1)）。
- **重命名父目录 O(1)**：目录改名时仅更新该目录节点自身的 `Name` / `NameLower` / `PinyinSlot`，其下数十万子节点无需任何变动。
- **孤儿/软删除清理**：删除文件时仅标记 `EntryFlags.IsDeleted` 并从 `_frnToSlot` 移除；当墓碑比例超过 15% 且引擎空闲时，后台触发一次紧凑重建（Compaction）。
- **路径回溯缓存**：拼接完整路径时，利用 `ParentSlot` 直接向上遍历至卷根（如 `C:\`），使用 `ArrayPool<char>` / `stackalloc` 零额外分配组装字符串；仅对最终 Top 150 结果执行。

## 2. NTFS 初扫、USN 实时增量与异常恢复

### 2.1 卷发现与过滤（P0 仅接管本地 NTFS）
- 启动时通过 `DriveInfo.GetDrives()` 筛选 `DriveType.Fixed` 且 `DriveFormat == "NTFS"` 的卷。
- 跳过不可访问卷（如未解锁 BitLocker），记录 `VolumeStatus.Error` 并在状态接口暴露，绝不抛出未捕获异常阻塞其他卷。
- 默认内置排除路径前缀（可配置覆盖）：`\$Recycle.Bin`、`\System Volume Information`、`\$Extend`。

### 2.2 初扫流程（`FSCTL_ENUM_USN_DATA`）
1. 通过 `CreateFileW("\\\\.\\C:", ...)` 打开卷句柄（需要管理员/SYSTEM 权限）。
2. 调用 `FSCTL_QUERY_USN_JOURNAL` 获取当前 `UsnJournalID` 和 `NextUsn` 作为**增量起点水位线**（若卷未开启 USN，先调用 `FSCTL_CREATE_USN_JOURNAL`）。
3. 分批调用 `FSCTL_ENUM_USN_DATA`（64 KB 缓冲区）枚举所有 `USN_RECORD_V2`（兼容 V3 回退），批量填充 `FileNode` 与 `_frnToSlot`。
4. 初扫完成后执行一次线性扫描，将所有节点的 `ParentFrn` 解析为 `ParentSlot`，并按每 250ms 节流向 UI 推送 `index.progress` 事件。
5. **快照扩展点**：定义 `ISnapshotStore` 接口（`TryLoadAsync` / `SaveAsync`），P0 使用 `NullSnapshotStore`（纯内存启动重扫），后续版本无侵入接入二进制快照 + USN 追平。

### 2.3 增量监听与异常恢复状态机（`FSCTL_READ_USN_JOURNAL`）
每个 NTFS 卷独立运行一个后台监听循环：
- 监听关键 `Reason` 掩码：`FILE_CREATE`、`FILE_DELETE`、`RENAME_OLD_NAME`、`RENAME_NEW_NAME`、`CLOSE`（仅在 `CLOSE` 时提交完整变更，避免半成品事件抖动）。
- 增量变更加锁策略：批量收集 50ms 窗口内的 USN 变更，获取写锁一次性应用到 `VolumeIndex`（微秒级写锁，不阻塞读）。
- **异常恢复规则**：
  - `ERROR_JOURNAL_ENTRY_DELETED` / `ERROR_JOURNAL_NOT_ACTIVE`（USN 日志溢出回绕或被系统重建）：自动丢弃该卷索引并触发单卷静默全量重扫。
  - **热插拔/卷移除**：监听 `WM_DEVICECHANGE`（或轮询挂载卷变化），移除已卸载卷释放内存；新接入本地 NTFS 卷自动启动初扫。

## 3. 中文拼音索引（按需轻量策略）

- **触发条件**：仅当 `Name` 中包含 CJK 统一表意文字（`0x4E00–0x9FFF`）时置位 `EntryFlags.HasCjk` 并生成拼音条目，跳过 85%~95% 的纯英文系统与代码文件。
- **数据存储**：`PinyinPool` 存放紧凑结构体 `PinyinEntry(string Full, string Initials, string? AltFull, string? AltInitials)`。
- **多音字策略**：内置静态压缩码表（约 20,900 常用汉字，编译期嵌入只读数组，零外部文件依赖、AOT 友好）。对高频多音字（如 `重/长/行/乐/调/数/藏/参/校` 等约 200 字）保留最常用 1~2 个读音，避免笛卡尔积爆炸。
- **示例**：`重庆银行报表.xlsx` → `Full="chongqingyinhangbaobiao"`, `Initials="cqyhbb"`, `AltFull="zhongqingyinhangbaobiao"`, `AltInitials="zqyhbb"`。

## 4. 毫秒级并发检索与静态打分算法

### 4.1 查询解析（Query Parser）
用户输入按空格拆分为多个 Token（支持引号短语），按规则分类：
- **路径片段 Token**：包含 `\` 或 `/`（如 `work/doc`），要求文件的完整父路径链包含对应目录名片段。
- **扩展名过滤 Token**：以 `.` 开头且长度 <= 8（如 `.pdf`），优先按后缀精确过滤。
- **普通关键词 Token**：同时支持英文子串/模糊、汉字子串、拼音全拼前缀、拼音首字母连续子串匹配。

### 4.2 并发扫描与取消机制
- 读多写少：检索阶段持有读锁（`ReaderWriterLockSlim.EnterReadLock`），各 NTFS 卷通过 `Parallel.ForEach` 分片并行扫描（按 CPU 核心数分块，每扫描 4,096 条检查一次 `CancellationToken.IsCancellationRequested`，用户敲新字时 1ms 内中止旧扫描）。
- 每个工作线程维护一个本地定长最小堆（Min-Heap，容量 150），扫描结束再归并取全局 Top 150，避免对 200 万条结果全量排序。

### 4.3 静态基础打分模型（`BaseScore`）

| 匹配层级 | 基础分值 | 说明 |
| :--- | :--- | :--- |
| 文件名完全匹配（忽略扩展名） | +1000 | 如搜 `readme` 命中 `README.md` |
| 文件名前缀匹配 | +700 | 如搜 `snap` 命中 `SnapFind.sln` |
| 拼音首字母前缀 / 全拼前缀 | +650 | 如搜 `zs` 命中 `张三简历.docx` |
| 驼峰/分词边界匹配 | +500 | 如搜 `qs` 命中 `QuickSwitch.cs` |
| 连续子串 / 拼音中间匹配 | +350 | 如搜 `find` 命中 `my_snapfind.zip` |
| 路径深度惩罚 | `-5 * depth` | 目录越浅越靠前 |
| 目录加权 | `+30`（当 `filter=All`） | 轻微倾向常用项目目录 |
| 隐藏/系统文件惩罚 | `-200` | 将系统缓存与临时文件压至底部 |

注：此处的 `BaseScore` 为阶段一静态分；前端收到 Top 150 后，将与本地 Frecency 热表及插件结果共同完成阶段二最终排序。

## 5. 验收标准（供 Antigravity 自动化测试）

1. **内存指标**：单卷模拟/实测 100 万条目（含 10% 中文文件名），引擎常驻内存增幅 <= 130 MB（200 万条目 <= 250 MB）。
2. **速度指标**：NVMe 固态盘 100 万条目初扫 < 2 秒；单次中文拼音/多词检索 Top 150 延迟 P95 < 10 ms。
3. **实时性**：在资源管理器中新建、重命名、删除、移动文件后，500 ms 内在引擎查询结果中准确反映。
4. **抗中断**：以 50 ms 间隔连续发送 20 次查询并取消前 19 次，CPU 无死锁、内存无泄漏、仅最后一次返回有效结果。
