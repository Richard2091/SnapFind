# SnapFind oneshot 脚本插件示例（PowerShell）：输入 `guid ` 生成新的 GUID，回车复制。
# 协议：从 stdin 读取一行 JSON 请求，向 stdout 输出一个 JSON 响应后退出。
# 宿主已把控制台输入/输出编码切换为 UTF-8，中文可直接输出。

$request = [Console]::In.ReadLine() | ConvertFrom-Json
$guid = [guid]::NewGuid()

$formats = @(
    @{ Id = 'lower'; Text = $guid.ToString('D'); Note = '标准格式（小写）' },
    @{ Id = 'upper'; Text = $guid.ToString('D').ToUpperInvariant(); Note = '标准格式（大写）' },
    @{ Id = 'plain'; Text = $guid.ToString('N'); Note = '无连字符' },
    @{ Id = 'braces'; Text = $guid.ToString('B').ToUpperInvariant(); Note = '注册表格式（带花括号）' }
)

$score = 900
$items = foreach ($f in $formats) {
    [ordered]@{
        id       = $f.Id
        title    = $f.Text
        subtitle = "$($f.Note) · 回车复制"
        score    = $score
        exec     = [ordered]@{ kind = 'copyText'; target = $f.Text }
    }
    $score -= 10
}

[ordered]@{ id = $request.id; items = @($items) } | ConvertTo-Json -Depth 5 -Compress
