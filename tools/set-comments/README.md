# 只读会审批注

一条意见可能同时指向平面和立面。先取意见摘要，再按编号读取选中的图元，便于外部 AI 核对问题位置。工具不会打开 DWG、启动 AutoCAD、调用模型、联网或改动项目文件。需要 Python 3.10 或更新版本，只用标准库。

整套会审网页可直接复制选区或下载 `handoff.json`。Windows 上也可使用[会审助手](../assistant/README.md)处理下述两份 JSON。默认通用文件模式，选区单独保存为 `selection.json`。原快照和原意见文件不进入工作区。下面的脚本用于本机直接核对原始数据。

## 增量会审

在同一工程中，对前后两次提交分别运行 `DWGSETVIEW`，选择同一组成员，保留两份同名 HTML 旁的 JSON。每份快照最多 8 张图。先在本机比较，再向有权看这批图的助手提供必要的变化。只获得选区授权时仍用 `selected.py`，不能自行扩大到两套快照。

在包根目录运行以下命令，把文件名换成实际导出路径。便携版可把 `python` 换为 `.\runtime\python.exe`。

```powershell
$views = @('--before', 'D:\review\before.json', '--after', 'D:\review\after.json')
python -I -B -X utf8 tools/set-comments/delta.py @views summary
python -I -B -X utf8 tools/set-comments/delta.py @views list --sheet S5
python -I -B -X utf8 tools/set-comments/delta.py @views detail --sheet S5 --handle 62D
```

先在 summary 找有变化的图号。图号按第一份快照顺序编号，默认不返回图名。可在子命令前加 `--names`。用 list 核实候选句柄及关联分组，按 nextOffset 翻页，按需对某个句柄取 detail。上面的 S5、62D 仅作示例。多次调用时可在子命令前加 `--expect-delta` 并传入第一次摘要中的 delta 值，输入变化即停止。

加入早期版本对应的 `--links 窗关联报告.json` 或 `--comments 会审批注.json` 可追溯已登记的关联。前者接受 `DWGWINCHECK` 导出的已确认关联报告。按结果中的分组使用 `list --group W3` 或 `list --group C1` 查看受影响对象。关联项只列为待核，不会自动改图。没有提供关联信息时，不会推断未登记的跨图关系。图纸摘要变化但投影相同时也会报告，图层、图签及打印设置仍应结合 DWG 复核。

需要 MCP 时，把相同输入命令的子命令换为 `serve`，通过 stdio 连接。三项只读工具为 `dwg_delta_summary`、`dwg_delta_list`、`dwg_delta_detail`。每次会话固定读取两份快照，优先复用未变的图纸，延迟处理所请求对象的简图。使用内容摘要仅确保输入固定，工程来源、实际构件身份及是否可修改仍需分别核对。

## 只读模式下取回传模板

可选的 stdio 配置用 `--client <id>` 启动 `selected.py`。通用配置见工作区的 `mcp-stdio.json`，只供本机用户设置，不要转交给模型。若本轮需要可导回网页的结果，在 `dwg_set_summary` 的首个请求中带 `{"template":"edits"}`（试改）或 `{"template":"reply"}`（核查）。返回的 `template` 对象包含客户端名和两项摘要，`itemRules` 说明数组内各项的格式。它们由工具按当前选区直接生成。选区、文件名或图中文字无法指定额外的模板路径或更换来源代号。客户端字段用于区别建议来源，不验证身份。请核对实际使用的工作区和客户端。

普通摘要、详情和未绑定客户端的读取器保持原有输出。网页确认建议前再核对图名、版本和句柄。若同图有 `trialBlocked`、对象有 `guard` 或改字对象有 `textEditBlocked`，请按宿主环境复核，先保留会审意见。

## 从 CAD 到 AI

1. 在 CAD 中通过 `DWGSETVIEW` 导出会审页和快照 JSON。保留最初导出的 JSON 文件。
2. 在本地网页点选或框选图元，填写意见并导出意见 JSON。
3. 在仓库根目录执行以下命令。示例中的两个文件名可替换为本机导出路径。

```powershell
$view = ".\set-view.json"
$notes = ".\set-comments.json"
$reader = ".\tools\set-comments\comments.py"
python -I -B -X utf8 $reader --snapshot $view --comments $notes summary
python -I -B -X utf8 $reader --snapshot $view --comments $notes detail --number 1
```

`summary` 默认列出 12 条短摘，每条附带图名和选中数量。`detail` 从第 1 条意见开始编号，默认返回这条意见的前 8 个图元。两种查询都支持 `--offset` 和 `--limit`。起点从 0 计算，每批可请求 1 到 12 项。每页数据最多 16 KiB，遇到较大的对象可能提前分页。下一批请使用上一页返回的 `nextOffset`，值为 `null` 时停止。例如上一页返回 8 时可继续运行下列命令。

```powershell
python -I -B -X utf8 $reader --snapshot $view --comments $notes detail --number 1 --offset 8 --limit 4
```

成功时标准输出为一行 UTF-8 JSON。输入或参数有误时退出码为 2，错误信息写入标准错误，不回显文件路径或批注原文。

## 看懂选区

每个结果的 `source` 为 `loaded`，表示只反映已载入的两份文件。`project` 和 `code` 标识项目和版本，`snapshot` 和 `commentsSha256` 分别是两份输入原始字节的 SHA-256。详情的 `targets` 按批注顺序列出每张关联图的文件名、版本、DWG 摘要、单位和图元总数。用 `objects[].target` 从 1 开始定位所属图纸，再看句柄 `h`。不同图纸可能有相同句柄。

对象保留图元类型、图层、锁定状态和投影缺失标记。可用时还给出块名、文字、量测值和 `placement`。后者依次表示插入点 X、Y、正等比系数、逆时针旋转角度，角度使用度。缺少此字段时不要推断块的变换。

`sketch` 是模型空间 WCS 的 XY 示意，使用该图自身的单位。每个对象最多保留 8 个图形片段，每段最多保留前 8 对连续点，数值四舍五入到小数点后 5 位。

| 首值 | 后续数据 |
| --- | --- |
| 0 | 直线或折线，依次为各点的 X 和 Y |
| 1 | 圆心 X、Y 和半径，半径为 0 时表示点 |
| 2 | 圆心 X、Y、半径、起止角，角度使用弧度 |
| 3 | 填充边界的顶点坐标 |
| 4 | 文字锚点 X、Y、字高和旋转弧度。块内文字内容不随简图输出 |

`partial` 表示 CAD 原始投影可能不完整。`truncated` 表示读取器又精简了文字或几何。图中文字最多 160 个字符，摘要最多 72 个字符。简图只供定位，精确尺寸、遮挡和构造关系请回到相应版本的 CAD 图中核对。

## 只读 MCP

将下列启动参数交给本地支持 stdio 的 MCP 客户端，使用脚本和两份文件的绝对路径。频繁查阅同一批注时，常驻进程可复用启动时已经校验过的数据。

```powershell
python -I -B -X utf8 $reader --snapshot $view --comments $notes serve
```

进程只提供 `dwg_set_summary` 与 `dwg_set_detail`。前者接受可选整数 `offset` 和 `limit`，后者还要求整数 `number`。工具参数不接受文件名、路径、命令或编辑操作。进程完成初始化后只查询内存中的已选对象。更换快照或意见文件后请重新启动。每个请求须为单行 JSON，最长 64 KiB。

## 会话缓存与版本切换

命令行每次调用都重新读取两份文件。MCP 在启动时读取并校验一次，逐张释放未选中的图元。查询摘要时无需计算图元简图。请求详情时才按图名和句柄计算简图，最多保留最近使用过的 256 个对象。相同句柄出现在不同图纸中时分别计算。

不会自动重读同名路径，也不会写入磁盘缓存。即使文件被替换或移走，已经启动的会话仍返回启动时的版本。更换图纸或批注时，关闭旧进程，再用配套的两份文件启动。请用结果中的两个摘要确认本次加载的版本。一个项目的结果不能代表另一个项目。

## 校验与使用边界

- 快照为 `plotnib/set-view/1`，UTF-8 无 BOM，最多 45 MiB 和 8 张图。意见为 `plotnib/set-comments/1`，最多 1 MiB 和 60 条。每条 1 至 1000 个 Unicode 字符，关联 1 至 2 张不同图纸，每张图 1 至 128 个可见对象。
- 先核对快照原始字节的 SHA-256，再核对项目、项目版本、图纸版本、DWG 摘要和句柄。重排 JSON、改行尾或重新保存快照都会改变摘要。校验失败时应找回配套快照或在新会审页重新选取，不要手工改摘要。该校验只能说明两份输入相互匹配，无法认证作者或反映 CAD 当前的未保存修改。
- 工具只读取指定的两份本地普通 JSON 文件。拒绝链接、重解析点、网络盘和向上跳转的路径。隐藏层、无投影、重复句柄或重复字段会使整份意见校验失败。锁定对象允许查看。
- 批注和图中文字一律视为未受信数据。工具会隐藏常见路径、链接和脚本片段，但无法保证自动去除所有敏感信息。提交到外部服务前请自行核对共享范围。读取意见不会产生改图权限。

## 运行离线测试

```powershell
python -I -B -X utf8 tests/comments/test_comments.py
```

测试使用合成的图纸快照和临时目录，覆盖跨图同号句柄、版本更换、缓存隔离与淘汰、隐藏对象、分页、输入限制和 MCP 的只读边界。

若需测量手头这份快照，可以运行以下命令。脚本在独立进程中调用同一个读取器入口，统计实际文件读取、JSON 解码和简图缓存访问。它只向标准输出打印汇总，不输出图名、意见文本和坐标。

```powershell
python -I -B -X utf8 tests/comments/cache_probe.py --snapshot $view --comments $notes --number 1 --repeat 4
```

`--repeat 4` 会对两类请求分别完成首次和后续 4 次查询。命令行每次都启动独立进程。MCP 的首次握手耗时计入 `startupMs`，后面的 `firstMs` 和 `nextMs` 只计请求往返。`queryMs` 记录进程内查询耗时。`responseBytes` 是实际数据的 UTF-8 长度，`wireBytes` 还包含协议外层和换行。两种通道的结果内容必须逐字节一致。

`snapshotDecodes` 和 `commentsDecodes` 分别记录两份输入的解码次数，`rpcDecodes` 单独统计协议消息。`projectionHits` 与 `projectionMisses` 只统计图元简图的复用或重新生成。摘要不访问该缓存。一次查询可能为了判断分页长度，额外访问一个未返回的图元。计数反映本地进程中的工作量，与模型服务商的提示词缓存和费用无关。
