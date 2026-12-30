# 从自然语言定位到 CAD 对象

用户说「打开机架图，切到 A2，选中电机」时，先判断用户指的是名为“电机”的块还是“电机”这段文字。用现有信息确定完整文件名和布局。同名或用途不明确时，展示候选让用户选择。不要把近似名称、上张图的句柄或文件顺序当成确定目标。

## 对话侧栏快查

AutoCAD 2024 本机试用版 0.17 起，在需要用户看图时按以下顺序操作。各步可独立重试。

1. 在插件根目录用 Windows PowerShell 调用 `powershell.exe -NoProfile -File .\tools\navigation.ps1 -Action state`，核实对应的文档和布局。如需切图，先用下文的 open 和 layout，再读状态。用户只想看网页时，无需先更改 CAD 选择集。
2. 运行 `powershell.exe -NoProfile -File .\tools\navigation.ps1 -Action studio -NoPanel`。核对返回的 ok、pid、file、layout 和 url。仅使用刚返回的本机回环页面，避免把临时地址贴进项目或发送给外部工具。默认浏览器回退仅在内置浏览器不可用时使用。
3. 按地址的源和路径复用当前对话里的可见内置浏览器标签页，忽略片段。新会话可以复用已失效的 Studio 标签，保留其他会审标签。没有标签时用可见方式新建。保留用户操作的页面，交付时标为可继续使用。不要只返回网页链接或截图。
4. 获取本页 WebMCP 工具列表，使用本次实际返回的工具名。调用 `get_review_state`，按需传 `readCad: true` 读取 CAD 选择。用 `list_issues` 列问题或 `find_objects` 按 query 搜索。多个对象让用户选，禁止自动取第一项。唯一匹配后用 `focus_issue` 传 id，或用 `focus_object` 传 drawing、layout、handle。回读选中编号和缩放。`show_drawing` 返回全图。没有工具时可用搜索框、结果按钮或页面自身的 #handle=编号 与 #issue=检查项 标识。
5. 网页高亮只改变预览。用户可点单个编号后按「在 CAD 中定位」，或在 CAD 选中后按「读取 CAD 选择」。用户要求助手直接在 CAD 中选中时使用下方原生定位，核对整条路径、布局和编号。文档、布局或快照变化后重新获取页面，不向其他图纸发送旧编号。

从 0.17.1 起，用户要看实际 CAD 显示时选「CAD 原图」或调用 `show_cad_view`，用 `get_review_state` 确认 display 为 cad、frame 非空且没有 frameError。如果最小化使绘图区过小，预览会暂停更新，恢复窗口即可。切换布局、换图后不要沿用旧链接。若 WebMCP 注册已变更，请重新获取工具列表。

点击检查结果会切到图元快查。这里使用本机只读投影，重合检查只针对当前空间中可见的二维几何。布局不展开视口模型，未完整投影的对象回到 CAD 核对。同名提示供查找，不能据此删图。快查没有改图、导出和保存权限。重新调用可刷新，当前会话在关闭该图、替换页面或两小时到期时失效。

## 直接在 CAD 操作

在桌面 AutoCAD 2024 的空闲命令行输入 `DWGNAV`。从上到下依次是图纸、布局和查找框。可点「打开…」选择本机 DWG。输入后回车。`PLOTNIB` 或 `DWGSTUDIO` 优先复用可见快查页，没有已连接的网页时用默认浏览器打开。

- `在模型里，查找图块 电机`
- `切到「PN-A2」布局，定位文字「LOBBY」`
- `#2CE` 代表当前图、当前布局中的对象句柄。换图后须重新确认。
- `打开「测试.dwg」，切到 A2 布局，定位文字 大厅` 可以按唯一文件名切换已开图纸。未打开的图纸使用完整绝对路径。

多个结果时，点击相应行或用方向键选择后回车。返回会恢复上个图纸、布局、视图和仍有效的原选择。再次返回可在两个位置间切换。关闭或另存后可能无法回到上个位置。取消选择只清除当前选择。

## 助手直接操作

使用本机当前用户安装的 0.16 试用版。需有一个已启动的 AutoCAD 2024 和空闲文档。在项目根目录用 Windows PowerShell 5.1 执行。给用户看图时保留面板，静默测试可加 `-NoPanel`。不要把任意用户输入拼成 CAD 命令。

```powershell
$tool = '.\tools\navigation.ps1'
$state = powershell.exe -NoProfile -File $tool -Action state | ConvertFrom-Json
if (!$state.ok) { throw $state.message }
$file = 'D:\示例\机架.dwg'
powershell.exe -NoProfile -File $tool -ProcessId $state.pid -Action go -Drawing $file -Layout A2 -Block 电机
powershell.exe -NoProfile -File $tool -ProcessId $state.pid -Action state
```

- 先读 `state` 核对 `pid / documents / file / layouts / layout / selection / view`。视图数据依次为中心 X、Y、宽、高。状态读取走 COM，无需向命令行发送字符串。
- `open -Drawing` 打开或激活，`layout -Drawing -Layout` 切当前图的布局，`locate -Drawing -Layout` 只在当前图定位。一次完成用 `go`。定位目标在 `-Text`、`-Block`、`-Handle`、`-Query` 中选四者之一。需要显式指定图纸和布局。
- 回读并核对 `file`、`layout`、`selection` 与返回的 `target.handle` 一致，再告诉用户可以接手。只要定位就停在选中状态。用户要回上一步用 `-Action back`，取消选择用 `-Action clear`。
- `ambiguous` 由用户在结果面板点选，不替用户挑第一项。`not_found`、`wrong_layout` 等按消息说明原因。命令超时先回读，不自动重发。若打开新图后目标未找到，新图可保留在标签栏，优先恢复原视图。助手遇到多个 CAD 进程、正在执行命令、权限或加载提示时停止切换，用户可在目标窗口使用内置定位页。

## 范围

文字和块名按所在空间的顶层对象完整匹配，不区分大小写。块内文字、属性、外参内部对象、视口内的模型内容不按纸面文字检索。模型对象选 Model。一次列出最多 50 条，扫描超过 10 万个图元请用句柄。不开关图层，不修改几何或主动保存文件。切换布局、视图和选择可能影响 AutoCAD 的会话状态。改图、保存、版本回退和合入仍用原来的流程。
