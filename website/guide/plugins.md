---
title: 插件开发
description: 用清单为普通文件添加自定义类型标签，向常用工具注册动作，或编写脚本和程序集插件。
---

# 插件开发

只想让搜索结果把图像源文件标为「设计稿」？可以直接使用[文件类型插件](#file-types)。要给现有插件加一个能直接输入的别名，请看[注册常用工具](#common-tools)。

::: info 版本说明
本地生成的 0.9.1 安装包已包含文件类型声明与常用工具注册。已有脚本和程序集插件可以继续使用原有接口。
:::

| 类型 | 适合 | 触发方式 | 语言 |
| --- | --- | --- | --- |
| **文件类型插件** | 为已有文件结果标注更具体的类型 | 按文件扩展名自动匹配 | 只需清单 |
| **脚本插件** | 网页搜索、小工具、调用 API，几分钟就能写完 | 输入**触发词 + 空格** | 任何能读写标准输入输出的语言：Python、PowerShell、Node.js… |
| **DLL 插件** | 需要常驻内存、复杂交互或高性能的扩展 | 触发词，或参与全局搜索 | C#（.NET 10），引用 `SnapFind.PluginSdk` |

## 插件开发许可

插件开发工具包 `SnapFind.PluginSdk` 采用 MIT 许可，全文见仓库中的 `src/SnapFind.PluginSdk/LICENSE`。如需复制或修改内置插件（`src/Plugins`）或示例插件（`samples/plugins`）中的项目原创代码，请遵循 MPL-2.0。各项许可的适用范围见仓库根目录的 `LICENSING.md`。

## 插件目录

每个插件占用一个独立子目录。建议用插件标识作为目录名。

```text
%AppData%\SnapFind\plugins\          ← 便携模式为 <程序目录>\data\plugins\
├── README.md                        ← SnapFind 自动生成的简要说明
├── design\
│   └── plugin.json
├── web-search\
│   ├── plugin.json
│   └── main.py
└── guid\
    ├── plugin.json
    └── main.ps1
```

- 以 `.` 或 `_` 开头的子目录会被忽略，可用来临时停用插件或存放草稿。
- 插件只在 SnapFind 启动时加载，**新增或修改插件后需要重启 SnapFind**（输入 `>quit` 退出后重新打开）。
- 在搜索框输入 `>diag` 可以查看每个插件的加载状态与错误原因。

## 用扩展名识别文件类型 {#file-types}

把下面的清单保存到插件目录中的 `design\plugin.json`，也可以直接复制仓库中的 `samples/plugins/design`。这个示例只需一份清单，重启后搜索 `海报.PSD`，文件名后的「图片」会变为「设计稿」。

```json
{
  "id": "design",
  "name": "设计类型",
  "type": "fileTypes",
  "fileTypes": [
    { "id": "artwork", "label": "设计稿", "extensions": [".psd", ".psb"] }
  ]
}
```

已有脚本或程序集插件也可以在自己的清单中添加 `fileTypes` 数组，保留原来的 `type`。插件成功加载后才注册类型。纯声明插件需显式写入 `"type": "fileTypes"`，无需脚本、触发词或程序集。

| 字段 | 规则 |
| --- | --- |
| `id` | 类型在本清单中的唯一标识，遵守下文的插件标识格式 |
| `label` | 去除首尾空白后为 1–32 个字符，不能含控制字符。可用「设计稿」「三维模型」等简短名称 |
| `extensions` | 非空数组。每个扩展名以一个点开头，后面可有 1–32 个英文字母、数字、下划线、连字符或加号。不区分大小写，取文件名的最后一个后缀，压缩包 `a.tar.gz` 对应 `.gz` |

对普通文件，先匹配插件声明，再查内置的图片、视频、音频、文档、压缩包、程序和代码等分类。没有命中或没有扩展名时显示「文件」。目录、应用和插件返回的搜索结果不参与扩展名匹配，无法识别来源的结果显示「未知」。分类仅影响标签，原有排序、筛选和打开方式保持不变。

插件目录按名称排序加载，忽略大小写。同一扩展名由先注册的有效声明占用。同一清单内的重复类型标识和无效声明会被忽略，其他有效声明仍可用。纯声明插件没有任何可用规则时会报告加载失败。

要单独设置「设计稿」的文字和底色，在[主题的类型标签配置](./themes#result-badges)中使用 `type:design:artwork`。键名由清单标识和类型标识组成，修改显示文字不会改变配色键。

## 注册常用工具 {#common-tools}

复制仓库中的 `samples/plugins/guid` 并重启应用。打开「偏好设置 → 快捷搜索」，开启「常用工具」，在「常用工具列表」中确认「复制唯一标识」已启用。在搜索框直接输入 `newid` 或 `newguid`，选中该工具并按回车即可生成并复制一个新标识。

下面是示例清单里负责注册的部分。将 `tools` 放在脚本或程序集插件的清单根节点，和 `id` 同级。

```json
{
  "tools": [
    {
      "id": "lower",
      "name": "复制唯一标识",
      "description": "生成小写的唯一标识并复制到剪贴板",
      "aliases": ["newid", "newguid"]
    }
  ]
}
```

- 每份清单最多声明 32 项工具，超出会忽略整组声明。工具 `id` 在插件内唯一，格式与插件标识相同。`name` 必填，最多 32 个字符。`description` 可省略，最多 128 个字符。名称和说明均不得含控制字符。
- 每项工具需提供 1–8 个别名。别名由 1–16 个英文字母、数字、连字符或下划线组成，首字符须为字母或数字。大小写不影响匹配，同一工具的重复别名会合并。
- `f`、`file`、`folder`、`settings`、`diag`、`reindex`、`quit` 及内置工具别名已保留。若工具标识重复，或任一别名无效或已被占用，系统会略过该项并在诊断报告中说明原因。
- 工具名称与别名支持模糊匹配。启用「执行命令」后，输入 `>` 可浏览命令与工具，输入 `>new` 可缩小范围。匹配工具时只查注册信息，选中并执行时才调用工具。普通插件查询仍按自身触发规则运行。

**脚本插件**收到一次普通查询，请求中的 `query` 是工具的局部标识。示例收到 `lower`，需返回一条 `id` 为 `lower` 且带有 `exec` 的结果。其他标识的结果不会被执行。支持的动作见下文的脚本通信协议。

**程序集插件**会收到一次 `ExecuteAsync(item, null, cancellationToken)` 调用。`item.ItemKey` 是 `plugin:插件标识:工具标识`。一个程序集包含多个插件时，工具只注册到元数据标识与清单标识一致的插件。

**单项开关**立即生效，同一工具的别名共用一个开关。也可以把完整工具标识加入 [配置文件](./config) 的 `search.disabledCommonTools`，例如 `["plugin:guid:lower"]`。这会保留原来的 `guid ` 前缀查询。修改清单、停用整个插件或修改触发词后，需要退出并重新启动应用。

## 五分钟写一个脚本插件

下面以仓库自带的示例 `samples/plugins/web-search` 为例：输入 `ws 关键词`，在必应、百度、GitHub、MDN 中搜索。

### 1. 创建 plugin.json

```jsonc
{
  // 示例：输入 `ws 关键词`，在常用站点中搜索（Python oneshot 脚本插件）
  "id": "web-search",
  "name": "网页搜索",
  "version": "1.0.0",
  "trigger": "ws",
  "command": "py",
  "args": ["-3", "main.py"],
  "timeoutMs": 1500
}
```

`plugin.json` 同样允许 `//` 注释与尾逗号。

::: tip 推荐用 `py -3` 启动 Python
直接写 `"command": "python"` 可能命中 Windows 自带的 Microsoft Store 占位别名而无法运行。Python 官方安装包自带的启动器 `py -3` 更可靠。
:::

### 2. 编写脚本

脚本每次被调用时，从标准输入读取**一行** JSON 请求，向标准输出写出**一个** JSON 响应后退出：

```python
import json
import sys
from urllib.parse import quote

ENGINES = [
    ("bing", "在必应中搜索", "https://www.bing.com/search?q={q}"),
    ("baidu", "在百度中搜索", "https://www.baidu.com/s?wd={q}"),
    ("github", "在 GitHub 中搜索", "https://github.com/search?q={q}&type=repositories"),
]


def build_items(query: str) -> list[dict]:
    if not query:
        # 没有 exec 的结果只作提示：回车不会执行任何动作。
        return [{"id": "hint", "title": "输入关键词开始搜索", "subtitle": "示例：ws snapfind 插件", "score": 100}]

    items = []
    for index, (key, title, url) in enumerate(ENGINES):
        target = url.format(q=quote(query))
        items.append({
            "id": key,
            "title": f"{title}：{query}",
            "subtitle": target,
            "score": 900 - index * 10,
            "exec": {"kind": "openUrl", "target": target},
        })
    return items


def main() -> None:
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8")

    request = json.loads(sys.stdin.readline() or "{}")
    query = (request.get("query") or "").strip()
    print(json.dumps({"id": request.get("id"), "items": build_items(query)}, ensure_ascii=False))


if __name__ == "__main__":
    main()
```

### 3. 放入插件目录并重启

把 `web-search` 文件夹复制到 `%AppData%\SnapFind\plugins\`，重启 SnapFind，输入 `ws snapfind` 即可看到结果。

## plugin.json 字段

| 字段 | 必填 | 说明 |
| --- | --- | --- |
| `id` | 否 | 插件唯一 ID，默认取目录名。1–64 位，以字母或数字开头，只能包含字母、数字、`.`、`-`、`_` |
| `name` | 否 | 显示名称，默认同 `id` |
| `version` | 否 | 版本号，如 `"1.0.0"`，默认 `1.0.0` |
| `type` | 否 | 可选 `"script"`、`"dll"`、`"fileTypes"`。省略时，声明了 `command` 即视为脚本插件，否则视为程序集插件 |
| `fileTypes` | 纯声明插件必填 | [按扩展名注册类型标签](#file-types)，脚本和程序集插件也可使用 |
| `tools` | 否 | 脚本和程序集插件可以[注册常用工具](#common-tools) |
| `trigger` | 脚本必填 | 触发词。1–16 位，以字母或数字开头，只能包含字母、数字、`-`、`_`；`f`、`file`、`folder` 为内置保留字 |
| `command` | 脚本必填 | 要启动的程序，如 `"py"`、`"node"`、`"powershell"`、`"pwsh"` |
| `args` | 否 | 传给 `command` 的参数数组，相对路径以插件目录为准 |
| `mode` | 否 | 运行模式，目前只支持 `"oneshot"`（每次查询启动一次进程）。常驻的 `"persistent"` 模式规划在 v1.1 |
| `timeoutMs` | 否 | 单次运行的超时时间，默认 1500，会被限制在 200–1500 之间；超时的进程会被强制结束 |
| `priority` | 否 | 整数优先级，默认 0 |
| `assembly` | 否 | 仅 DLL 插件：程序集文件名，默认为 `<目录名>.dll`，必须位于插件目录内 |

触发词与插件 ID 不能和其他插件重复；冲突时后加载的插件会被拒绝，原因可在 `>diag` 中查看。

## 脚本通信协议

### 请求（stdin）

用户输入 `ws 关键词` 时，SnapFind 启动一次脚本，并向 stdin 写入一行 JSON：

```json
{ "id": 1, "type": "query", "trigger": "ws", "query": "关键词", "scopePath": null }
```

| 字段 | 说明 |
| --- | --- |
| `id` | 请求编号，响应时原样带回；带回的编号不匹配时响应会被丢弃 |
| `type` | 目前固定为 `"query"` |
| `trigger` | 命中的触发词 |
| `query` | 触发词之后的文本（已去掉首尾空格），可能为空字符串 |
| `scopePath` | 限定的目录范围，通常为 `null` |

### 响应（stdout）

```json
{
  "id": 1,
  "items": [
    {
      "id": "r1",
      "title": "标题",
      "subtitle": "说明",
      "score": 900,
      "exec": { "kind": "openUrl", "target": "https://example.com" }
    }
  ]
}
```

| 字段 | 说明 |
| --- | --- |
| `items[].id` | 结果在本插件内的唯一标识，省略时按顺序编号 |
| `items[].title` | 标题，必填；为空的结果会被忽略 |
| `items[].subtitle` | 副标题，可选 |
| `items[].score` | 排序分数，默认 500，分数越高越靠前 |
| `items[].exec` | 回车时执行的动作，可选；省略时该结果只作提示，回车不执行任何动作 |

`exec.kind` 支持两种动作：

| kind | 作用 |
| --- | --- |
| `openUrl` | 用默认浏览器打开 `target`，只允许 `http://` 与 `https://` 网址 |
| `copyText` | 把 `target` 复制到剪贴板 |

每次最多显示 50 条结果。

### 编码与输出规则

- **全程 UTF-8**：SnapFind 会为脚本注入 `PYTHONUTF8=1` 与 `PYTHONIOENCODING=utf-8`；启动 `powershell` / `pwsh` 时会自动把控制台编码切换为 UTF-8。
- **stdout 只输出 JSON**：stdout 整体须为一个 JSON；若混有其他输出，只解析最后一行。调试信息请写到 stderr。
- 脚本以非零退出码结束且没有输出时，stderr 的最后一行会作为错误原因显示在 `>diag` 中。
- 脚本的工作目录是插件目录，环境变量 `SNAPFIND_PLUGIN_ID` 与 `SNAPFIND_PLUGIN_DIR` 分别为插件 ID 与插件目录。

### 运行时保护

- **防抖**：用户连续输入时，SnapFind 等待 100 ms 无新按键后才启动脚本，新的按键会取消旧的请求。
- **超时**：超过 `timeoutMs` 未退出的进程会被强制结束，不会拖慢搜索框。
- **熔断**：插件连续失败 3 次后会被暂停 30 秒，期间不再调用。

## PowerShell 脚本插件

仓库自带的 `samples/plugins/guid` 演示了 PowerShell 写法：输入 `guid ` 生成新的 GUID，回车复制。

```jsonc
{
  "id": "guid",
  "name": "GUID 生成器",
  "version": "1.0.0",
  "trigger": "guid",
  "command": "powershell",
  "args": ["-ExecutionPolicy", "Bypass", "-File", "main.ps1"],
  "timeoutMs": 1500
}
```

```powershell
$request = [Console]::In.ReadLine() | ConvertFrom-Json
$guid = [guid]::NewGuid()

$items = @(
    [ordered]@{ id = 'lower'; title = $guid.ToString('D'); subtitle = '标准格式 · 回车复制'; score = 900
                exec = [ordered]@{ kind = 'copyText'; target = $guid.ToString('D') } },
    [ordered]@{ id = 'plain'; title = $guid.ToString('N'); subtitle = '无连字符 · 回车复制'; score = 890
                exec = [ordered]@{ kind = 'copyText'; target = $guid.ToString('N') } }
)

[ordered]@{ id = $request.id; items = $items } | ConvertTo-Json -Depth 5 -Compress
```

::: warning Windows PowerShell 5.1 的编码陷阱
用 Windows 自带的 PowerShell 5.1（`powershell`）运行含中文的 `.ps1` 时，脚本文件必须保存为 **UTF-8 带 BOM**，否则中文会变成乱码。PowerShell 7（`pwsh`）没有这个限制。
:::

## 调试脚本插件

脚本插件只是一个普通的命令行程序，可以脱离 SnapFind 直接在终端里测试：

```powershell
cd "$env:AppData\SnapFind\plugins\web-search"
'{"id":1,"type":"query","trigger":"ws","query":"snapfind","scopePath":null}' | py -3 main.py
```

输出是一行合法的 JSON 即说明协议正确。若插件在 SnapFind 中没有反应：

1. 输入 `>diag`，在报告中查看该插件的加载状态与最近一次错误；
2. 确认触发词后面带了空格：`ws snapfind` 会触发，`wssnapfind` 不会；
3. 确认 `plugins.disabled` 中没有该插件的 ID。

## C# DLL 插件

DLL 插件运行在 SnapFind 进程内，可以保持状态、缓存数据，适合更复杂的扩展。内置的文件、应用、计算器与系统命令也都是基于同一套接口实现的。

### 接口

引用 `SnapFind.PluginSdk`（目标框架 `net10.0`，与 SnapFind 一同发布），实现 `ISnapFindPlugin`：

```csharp
namespace SnapFind.PluginSdk;

public sealed record PluginMetadata(
    string Id, string Name, Version Version,
    IReadOnlyList<string> TriggerKeywords, int Priority = 0);

public sealed record SearchQuery(
    string RawText, string QueryText,
    string? TriggerKeyword = null, string? ScopePath = null, int MaxResults = 50);

public sealed record SearchResultItem(
    string ItemKey, string Title, string Subtitle, double BaseScore, string? IconKey = null);

public sealed record ContextAction(string Id, string Label, string? Shortcut = null);

public interface IPluginContext
{
    string AppDataDirectory { get; }
    void LogInfo(string message);
    void LogError(string message, Exception? exception = null);
}

public interface ISnapFindPlugin : IAsyncDisposable
{
    PluginMetadata Metadata { get; }
    Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default);
    Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default);
}
```

### 示例

```csharp
using System.Diagnostics;
using SnapFind.PluginSdk;

namespace Hello;

public sealed class HelloPlugin : ISnapFindPlugin
{
    // 触发词 "bing"：输入 `bing 关键词` 时由本插件独占处理
    public PluginMetadata Metadata { get; } = new("hello", "必应搜索", new Version(1, 0, 0), ["bing"]);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
    {
        context.LogInfo("Hello 插件已加载");
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.QueryText))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        string url = "https://www.bing.com/search?q=" + Uri.EscapeDataString(query.QueryText);
        return Task.FromResult<IReadOnlyList<SearchResultItem>>(
            [new SearchResultItem(url, $"在必应中搜索：{query.QueryText}", url, 900)]);
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([new ContextAction("open", "打开", "Enter")]);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
    {
        Process.Start(new ProcessStartInfo(item.ItemKey) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
```

### 部署与加载规则

- 编译后把 `Hello.dll` 放到 `plugins\hello\hello.dll`（文件名默认与目录名相同），或在 `plugin.json` 中写 `{ "type": "dll", "assembly": "Hello.dll" }` 指定。
- 每个 DLL 插件在**独立的 `AssemblyLoadContext`** 中加载，私有依赖放在同一目录即可，不会与其他插件的依赖版本冲突。`SnapFind.PluginSdk` 由宿主共享，不要把它复制到插件目录（项目引用时设置 `<Private>false</Private>`）。
- 插件类型必须是**公开的、带无参构造函数**的 `ISnapFindPlugin` 实现。
- `InitializeAsync` 必须在 **3 秒**内完成，否则该插件不会被启用。
- `Metadata.TriggerKeywords` 非空时，用户输入触发词和空格才会查询该插件。为空时，插件会参与全局搜索。普通插件查询默认在 500 毫秒后收到取消请求，`QueryAsync` 应及时检查取消令牌并停止。忽略取消请求的插件仍可能拖慢搜索。脚本进程另有运行时限，由 `timeoutMs` 控制，默认 1500 毫秒，范围为 200 至 1500 毫秒。
- 运行时热卸载（不重启即更新 DLL）规划在 v1.1。

## 停用插件与修改触发词

无需删除文件，在 [`settings.jsonc`](./config) 中即可停用插件或修改触发词，重启后生效：

```jsonc
{
  "plugins": {
    // 停用的插件 ID 列表
    "disabled": ["guid"],
    // 把 web-search 的触发词从 ws 改为 s
    "triggerOverrides": { "web-search": "s" }
  }
}
```

::: danger 只安装你信任的插件
插件以你的用户权限运行，能访问你能访问的所有文件。请只安装来源可信的插件，安装前最好读一遍它的源码。
:::
