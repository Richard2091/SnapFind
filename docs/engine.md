# SnapFind NTFS 索引引擎与中文拼音检索规格书

> 所属项目：`SnapFind.Engine`（纯 .NET 10，零 UI 依赖，完全兼容 NativeAOT）
> 核心目标：200 万文件内存占用 < 200 MB（红线 250 MB），二进制快照冷启 < 200 ms，NVMe 无快照初扫 < 3 秒，增量实时同步，中文/拼音/路径检索 Top 150 < 10 ms

## 1. 核心内存数据结构（零托管引用 FRN 父子树）

为避免存储 200 万条完整路径及百万级托管 `string` 引用导致内存暴涨（>400 MB）与 Gen2 GC 卡顿，引擎按 NTFS 卷（`VolumeIndex`）独立管理，采用**纯值类型结构体数组 + 扁平 UTF-8 字节池（`Utf8NameArena`）**，仅在命中 Top-N 返回给前端时按需回溯拼接完整路径。

```csharp
[Flags]
public enum EntryFlags : byte
{
    None = 0,
    IsDirectory = 1 << 0,
    IsDeleted = 1 << 1,          // 软删除标记，后台低频压缩回收
    HasCjk = 1 << 2,             // 文件名含汉字（决定是否查拼音表）
    IsHiddenOrSystem = 1 << 3,
    IsExcluded = 1 << 4          // 命中排除目录（如 \$Recycle.Bin）及其后代子树
}

// 纯非托管值类型（零托管引用，GC 零扫描开销，24 字节对齐）
public struct FileNode
{
    public ulong Frn;            // NTFS 64-bit File Reference Number（高 16 位为序列号）
    public int ParentSlot;       // 预解析的父节点数组下标（-1 表示卷根，O(depth) 无哈希拼路径）
    public int NameOffset;       // Utf8NameArena 中的字节偏移
    public ushort NameLength;    // UTF-8 文件名字节长度
    public int PinyinSlot;       // 指向 PinyinPool 下标；无汉字时为 -1
    public EntryFlags Flags;
}
```

**关键索引映射与内存控制**：
- **消除托管引用与冗余副本**：不存托管 `string` 与小写副本（省去约 400 万个对象头/指针扫描及 ~90 MB 重复字符串）；`ParentFrn` 仅在初扫阶段用临时数组存放，解析完 `ParentSlot` 后立即释放。检索时直接基于 `ReadOnlySpan<byte>` 做按需 ASCII 大小写折叠匹配。
- **内存预算（200 万文件实测模型）**：`FileNode[]`（48 MB）+ `Utf8NameArena` 分段字节池（~50 MB）+ 紧凑 FRN 开放寻址哈希表 `_frnToSlot`（~55–65 MB）+ `PinyinPool`（~20 MB）≈ **170–185 MB**（远低于 250 MB 红线）。
- **重命名父目录 O(1)**：目录改名时仅追加写入新名到 `Utf8NameArena` 并更新该目录节点自身的 `NameOffset`/`NameLength`/`PinyinSlot`，其下数十万子节点无需任何变动。
- **孤儿/软删除清理**：删除文件时仅标记 `EntryFlags.IsDeleted` 并从 `_frnToSlot` 移除；当墓碑比例超过 15% 且引擎空闲时，后台触发一次紧凑重建（Compaction，同步紧缩 `Utf8NameArena` 空洞）。
- **路径回溯拼接**：利用 `ParentSlot` 直接向上遍历至卷根（如 `C:\`），使用 `ArrayPool<char>` / `stackalloc` 组装 UTF-16 完整路径；仅对最终 Top 150 结果执行。

## 2. NTFS 初扫、USN 实时增量与异常恢复

### 2.1 卷发现与过滤（P0 仅接管本地 NTFS）
- 启动时通过 `DriveInfo.GetDrives()` 筛选 `DriveType.Fixed` 且 `DriveFormat == "NTFS"` 的卷。
- 跳过不可访问卷（如未解锁 BitLocker），记录 `VolumeStatus.Error` 并在状态接口暴露，绝不抛出未捕获异常阻塞其他卷。
- 默认内置排除路径前缀（可配置覆盖）：`\$Recycle.Bin`、`\System Volume Information`、`\$Extend`。

### 2.2 初扫、二进制快照与 USN 追平（`FSCTL_ENUM_USN_DATA`）
1. **启动快照快路径（< 200 ms 冷启）**：定义 `ISnapshotStore` 接口，M1 即落地原生二进制快照。启动时尝试从 `%ProgramData%\SnapFind\cache\<VolumeGuid>.snap` 校验头信息（`Magic`、`SchemaVersion`、`UsnJournalID`、`LastUsn`），直接将连续的 `FileNode` / `Utf8NameArena` / `PinyinPool` 块载入内存后，立即调用 `FSCTL_READ_USN_JOURNAL` 从 `LastUsn` 增量追平；若无快照、`UsnJournalID` 变更或遇到 `ERROR_JOURNAL_ENTRY_DELETED`，自动回退全量初扫。
2. **卷句柄与根目录注入**：通过 `CreateFileW("\\\\.\\C:", ...)` 打开卷句柄（需要管理员/SYSTEM 权限）。**必须先通过 `GetFileInformationByHandle` 获取卷根目录（`C:\`，MFT #5）的真实 FRN 并注入 `_frnToSlot`（`ParentSlot = -1`）**——`FSCTL_ENUM_USN_DATA` 不会枚举卷根目录自身，若不预先注入会导致所有一级子目录变成孤儿。
3. **水位线先于枚举**：先调用 `FSCTL_QUERY_USN_JOURNAL` 记录起始 `UsnJournalID` 和 `NextUsn`（若卷未开启 USN，先调用 `FSCTL_CREATE_USN_JOURNAL`），再分批调用 `FSCTL_ENUM_USN_DATA`（64 KB 缓冲区）枚举 `USN_RECORD_V2`（兼容 V3 回退），并按每 250ms 节流向 UI 推送 `index.progress`。
4. **元数据与硬链接说明**：`USN_RECORD_V2` 不含文件大小与修改时间，初扫阶段严禁额外调用 `GetFileAttributesEx`（由 UI 侧对 Top-50 懒加载）；对于硬链接（如 `WinSxS`），`FSCTL_ENUM_USN_DATA` 按 MFT 记录输出主父目录，天然避免条目重复膨胀。
5. **原子落盘**：初扫或后台紧凑完成后，将快照写入 `.tmp` 临时文件并原子重命名替换，防止服务意外断电损坏快照。

### 2.3 增量监听与异常恢复状态机（`FSCTL_READ_USN_JOURNAL`）
每个 NTFS 卷独立运行一个后台监听循环：
- **监听掩码与幂等重放**：监听 `FILE_CREATE`、`FILE_DELETE`、`RENAME_OLD_NAME`、`RENAME_NEW_NAME`、`CLOSE`（仅在 `CLOSE` 时提交完整变更）。因初扫先记 `NextUsn` 后枚举，追平区间可能与初扫重叠，故应用增量变更必须**严格幂等**（`CREATE` 遇到已存在 FRN 时就地更新；`DELETE` 遇到不存在 FRN 时直接忽略）。
- **同句柄创建并删除优先序**：若单条 `CLOSE` 事件同时携带 `FILE_CREATE | FILE_DELETE`（短命临时文件），**必须优先执行 `FILE_DELETE`**，杜绝残留幽灵节点。
- **回收站与动态排除子树**：Windows 拖入回收站触发的是 `RENAME_NEW_NAME`（父目录变更为 `\$Recycle.Bin`）而非 `FILE_DELETE`。引擎在目录命中排除前缀时置位 `EntryFlags.IsExcluded`；当文件/目录发生 `RENAME_NEW_NAME` 迁移父节点时动态继承/重算排除标志（或检索命中后沿 `ParentSlot` 轻量校验排除标志），确保移入回收站的文件 500ms 内从搜索结果消失。
- **批处理锁与异常恢复**：批量收集 50ms 窗口内的 USN 变更，获取写锁一次性应用（微秒级写锁，不阻塞读）。遇到 `ERROR_JOURNAL_ENTRY_DELETED` / `ERROR_JOURNAL_NOT_ACTIVE` 时静默重扫该卷；监听 `WM_DEVICECHANGE`（或挂载卷轮询）自动接管/卸载热插拔本地 NTFS 卷。

## 3. 中文拼音索引（按需轻量策略）

- **触发条件**：仅当文件名包含 CJK 统一表意文字（`0x4E00–0x9FFF`）时置位 `EntryFlags.HasCjk` 并生成拼音条目，跳过 85%~95% 的纯英文系统与代码文件。
- **零引用存储**：`PinyinPool` 同样采用紧凑 UTF-8 字节块存储全拼、首字母及最多 1 组常用多音字备选（存放偏移/长度索引，不增加托管对象引用）。
- **多音字策略**：内置静态压缩码表（约 20,900 常用汉字，编译期嵌入 `ReadOnlySpan<byte>` 只读数组，零外部文件依赖、AOT 友好）。对高频多音字（如 `重/长/行/乐/调/数/藏/参/校` 等约 200 字）保留最常用 1~2 个读音，避免笛卡尔积爆炸。
- **示例**：`重庆银行报表.xlsx` → `Full="chongqingyinhangbaobiao"`, `Initials="cqyhbb"`, `AltFull="zhongqingyinhangbaobiao"`, `AltInitials="zqyhbb"`。

## 4. 毫秒级并发检索与静态打分算法

### 4.1 查询解析与 `scopePath` 子树快速剪枝
用户输入按空格拆分为多个 Token（支持引号短语），按规则分类：
- **目录作用域剪枝（`scopePath`）**：当指定 `scopePath` 时，先将路径解析为目标目录 `scopeSlot`；若仅搜单层直接子项直接比对 `ParentSlot == scopeSlot`（O(1)）；若需递归子目录，预先仅扫描全部目录节点（通常仅占总条目 ~10%，耗时 <1ms）构建后代目录集合，扫描文件时通过 `HashSet<int>` / 位图 O(1) 剪枝，严禁对 200 万文件逐个向上回溯父链。
- **路径片段 Token**：包含 `\` 或 `/`（如 `work/doc`），要求文件的完整父路径链包含对应目录名片段。
- **扩展名过滤 Token**：以 `.` 开头且长度 <= 8（如 `.pdf`），优先按后缀精确过滤。
- **普通关键词 Token**：基于 UTF-8 Span 零分配支持英文子串/模糊（按需 ASCII 大小写折叠）、汉字子串、拼音全拼前缀、拼音首字母连续子串匹配。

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

1. **内存指标**：单卷模拟/实测 100 万条目（含 10% 中文文件名），引擎常驻内存增幅 <= 100 MB（200 万条目 <= 200 MB，红线 250 MB）。
2. **启动与速度指标**：二进制快照冷启 + USN 追平 < 200 ms；无快照 NVMe 固态盘 100 万条目初扫 < 2 秒；单次中文拼音/多词/限定目录检索 Top 150 延迟 P95 < 10 ms。
3. **实时性与回收站过滤**：在资源管理器中新建、重命名、彻底删除、移动文件或将文件拖入回收站后，500 ms 内在引擎查询结果中准确反映（移入回收站后立即可见度消失）。
4. **抗中断**：以 50 ms 间隔连续发送 20 次查询并取消前 19 次，CPU 无死锁、内存无泄漏、仅最后一次返回有效结果。
