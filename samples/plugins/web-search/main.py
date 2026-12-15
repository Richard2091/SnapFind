"""SnapFind oneshot 脚本插件示例：输入 `ws 关键词`，在常用站点中搜索。

协议：从 stdin 读取一行 JSON 请求，向 stdout 输出一个 JSON 响应后退出。
"""

import json
import sys
from urllib.parse import quote

ENGINES = [
    ("bing", "在必应中搜索", "https://www.bing.com/search?q={q}"),
    ("baidu", "在百度中搜索", "https://www.baidu.com/s?wd={q}"),
    ("github", "在 GitHub 中搜索", "https://github.com/search?q={q}&type=repositories"),
    ("mdn", "在 MDN 中搜索", "https://developer.mozilla.org/zh-CN/search?q={q}"),
]


def build_items(query: str) -> list[dict]:
    if not query:
        # 没有 exec 的结果只作提示：回车不会执行任何动作。
        return [{"id": "hint", "title": "输入关键词，在必应 / 百度 / GitHub / MDN 中搜索", "subtitle": "示例：ws snapfind 插件", "score": 100}]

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

    items.append({
        "id": "copy",
        "title": f"复制：{query}",
        "subtitle": "复制到剪贴板",
        "score": 800,
        "exec": {"kind": "copyText", "target": query},
    })
    return items


def main() -> None:
    # SnapFind 已注入 PYTHONUTF8=1；这里再显式设置一次，方便在终端里单独调试。
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8")

    request = json.loads(sys.stdin.readline() or "{}")
    query = (request.get("query") or "").strip()
    response = {"id": request.get("id"), "items": build_items(query)}
    print(json.dumps(response, ensure_ascii=False))


if __name__ == "__main__":
    main()
