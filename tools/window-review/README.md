# 在外部 AI 中只读审阅跨图窗

这是一项可选工具。电脑已有 Python 3.10 或更高版本即可运行 `bridge.py`，只使用标准库。CAD 插件和离线核对页可单独使用。

## 先用示例试一遍

在插件根目录打开 PowerShell。示例中同一扇窗原宽 1500 mm，平面改至 1800 mm，立面改至 1700 mm。先看冲突，再按图纸与句柄定位，最后给工作副本列出待核任务。

```powershell
$bridge = '.\tools\window-review\bridge.py'
$report = '.\tests\bridge\demo.json'
$summary = python -I -B -X utf8 $bridge --report $report summary | ConvertFrom-Json
$summary.Counts
$pin = $summary.Baseline.ReportSha256
python -I -B -X utf8 $bridge --report $report --expect-sha $pin list --status conflict
python -I -B -X utf8 $bridge --report $report --expect-sha $pin locate --sheet S1 --handle A1
python -I -B -X utf8 $bridge --report $report --expect-sha $pin tasks --status pending --limit 2
```

示例共有 3 条，1 条 `conflict`、1 条 `boundary`、1 条 `current`。任务中有前两条。示例属于合成数据，没有对应 DWG。

实际使用时在 CAD 里运行 `DWGWINREVIEW` 获取候选，或运行 `DWGWINCHECK` 核对已登记关系。把 `$report` 换成命令行 `PLOTNIB_WINDOW_JSON` 后的一份本地 JSON 路径。输入须为 `plotnib/window-review/1`，`Sheets` 按 C# 导出格式存成 `[{"Key":"plan.dwg","Value":"…"}]`。HTML、DWG、目录和通配符均不能作为报告。

| 命令 | 对应 MCP 工具 | 结果 |
| --- | --- | --- |
| `summary` | `dwg_window_summary` | 各状态数量、待核数、继承数、版本待核数和图纸摘要 |
| `list --status pending` | `dwg_window_list` | 含平面和立面测量值及基准轴。默认 `all`，单页最多 8 条 |
| `locate --sheet S1 --handle A1` | `dwg_window_locate` | 限定图纸的十六进制句柄。单页最多 8 条 |
| `tasks --status conflict` | `dwg_window_tasks` | 精简的副本复核清单。默认 `pending`，单页最多 5 条，排除 `current` |

列表、定位和任务都支持 `--limit`、`--offset`。偏移从 0 开始，按当前筛选后的顺序计算。下一页使用返回的 `NextOffset`，`null` 代表结束。CLI 成功时以 JSON 写入标准输出，失败时以退出码 2 和简短错误退出。任务清单只输出到标准输出。

## 怎样解读证据

- 所有响应都带有 `Baseline`。用 `ProjectId`、`Code`、`LinkHead`、`ReportSha256` 和相关 `Sheets` 的 SHA-256 在 CAD 中复核提交基线。`LinkHead` 为空表示没有本地关联头。继承项还须核对该行 `SourceHeadId`。
- `S1`、`S2` 等是当前报告中 `Sheets` 数组顺序对应的代号，只在该报告内有效。`Row` 从 1 开始。图元用图纸代号和句柄共同定位。`Stale=true` 时先核实图元是否已删除或重建。
- `Plan` 和 `Front` 分别表示平面和立面。`Current` 是本次导出的已提交版本测值，`Baseline` 是登记时测值。`Left`、`Right`、`Width` 单位为毫米。`Divisions` 是从左向右的分格位置比例，`null` 代表未知，`[]` 代表已核实无中挺。
- `pending` 汇总除 `current` 外的所有状态。`exact` 仅代表候选几何相符，仍需人工确认。`boundary` 只能核对窗边。`review` 表示候选有差异。`ambiguous`、`unmatched`、`blocked`、`unsupported` 分别需要排查歧义、缺少匹配、对侧证据不足和无法读取的对象。
- 已登记关系中，`conflict` 表示双方把同一旧值改为不同结果，`drift` 表示两图不一致，`recheck` 表示版本或测量值变化，`missing` 表示未找到原表达。`WarningCount` 大于 0 时请回到 CAD 或离线页查看警告，空结果不代表整套图已通过审核。

报告反映已提交的模型空间。工具不会读取未保存修改或核验当前 DWG 内容。报告摘要只能识别快照变化，不能证明来源可信。基线变化后，请重新导出、核实并启动新会话。具体修改在独立工作副本中完成，登记和合入主稿由使用者在 CAD 中确认。

## 通过 MCP stdio 使用

配置支持本地 stdio 的客户端，按该客户端要求填入可执行程序和参数数组。请使用本机 Python、脚本和已选择报告的绝对路径。下方为启动参数示意。

```json
{
  "command": "C:/Python/python.exe",
  "args": [
    "-I", "-B", "-X", "utf8",
    "D:/example/tools/window-review/bridge.py",
    "--report", "D:/example/tests/bridge/demo.json",
    "mcp"
  ]
}
```

首次调用 `dwg_window_summary`，后续可传入同一份 `expectedSha256`。参数与 CLI 一致，去掉前缀 `--`。例如 `dwg_window_list` 接受 `{"status":"conflict","limit":3,"offset":0}`。工具参数没有文件路径、脚本、命令或写入操作。

服务仅实现 MCP `2025-11-25` 的本地工具子集。按[初始化流程](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle)协商后支持 `ping`、[工具发现与调用](https://modelcontextprotocol.io/specification/2025-11-25/server/tools)。成功结果同时含 `structuredContent` 和等价 JSON 文本。按 [stdio 传输规范](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports)逐行交换 UTF-8 JSON-RPC 消息。客户端关闭标准输入后进程退出，无监听端口和后台服务。未提供 HTTP 或云端连接。

## 读写边界和验证

- 启动时只读一次指定的普通本地 JSON，最大 24 MiB。拒绝符号链接、Windows 重解析点、UNC 路径、`..` 路径分量、重复 JSON 键、非有限数字、过深嵌套及不相容状态。原始导出名中的编号与摘要前缀也会校验。
- 运行时不检索目录、读取图纸、执行报告内文字、安装依赖、下载模型或写入文件。`-I -B` 隔离 Python 导入路径并关闭字节码缓存。测试程序会另行创建和清理临时测试文件。
- 输出省略真实图名、图中文字、范围标签、原因和警告原文。坐标、句柄、摘要仍属项目数据。接入云端模型前，请确认客户端将向何处发送结果。
- 每次最多 500 张图、10 万行记录、1024 条警告。每项最多 64 个分格位置。MCP 单条请求上限 64 KiB，每 10 秒最多 30 次工具调用，每会话最多 1 万个不同的请求 ID。
- 以下命令先运行离线自动化测试，再对一份指定报告交叉核对 CLI 和 MCP 的摘要、筛选、任务及可用的句柄定位。测试只使用本地子进程，未替代具体 AI 客户端的联调。

```powershell
python -I -B -X utf8 .\tests\bridge\test_bridge.py
python -I -B -X utf8 .\tests\bridge\test_bridge.py --report .\tests\bridge\demo.json
```
