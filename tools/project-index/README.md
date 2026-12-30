# 本机项目历史查询

在 CAD 里保存图纸、确认跨图窗，再用本工具查整套节点、图纸摘要和关联的来历。SQLite 是可以删除的本机副本，删除后可从同一项目重新导出。用于检查历史或给外部 AI 提供小范围信息，不提供改图、确认、撤销或合入入口。

## 从项目生成缓存

本预览使用 Windows 本机固定盘、64 位 .NET Framework 4.x 编译器及 Python 3.11 以上版本。Python 标准库须带 SQLite 序列化功能。无需启动 AutoCAD。以下 PowerShell 命令在插件源码根目录运行，项目路径指向已接入 PlotNib 的整套图纸文件夹。

~~~powershell
$project = 'D:\example\我的项目'
$tool = '.\tools\project-index\index.py'
$exe = & '.\tools\project-index\build.ps1'
$summary = & $exe $project | python -I -B -X utf8 $tool rebuild | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $summary.CacheId) { throw '未能生成快照，请核对本机项目。' }
$summary.Counts
$summary.Events
$cache = $summary.CacheId
$pin = $summary.Baseline.ManifestSha256
python -I -B -X utf8 $tool --cache $cache --expect-sha $pin versions --limit 3
python -I -B -X utf8 $tool --cache $cache --expect-sha $pin sheets --names
python -I -B -X utf8 $tool --cache $cache --expect-sha $pin links --status stale
~~~

编译程序只在临时目录中新建独立工具。导出器使用相同的 C# 历史模块，先核对整套节点、各图版本和数据块，再以只读方式短暂独占现有写锁，复查当前图纸并校验本地关联链与副本继承包。遇到损坏、锁竞争、回退未完成、正在保存或文件与历史不符时停止。请等待保存结束，再用 CAD 的 DWGPVERIFY 核对。缺失的锁或记录不会由查询工具补写。大项目重新导出时要读历史数据和当前 DWG，请避开集中保存时段。

## 按问题查询

下表中各命令都接在上述 Python 参数和缓存编号之后。

| 命令 | 可回答的问题 |
| --- | --- |
| summary | 有几个整套节点、多少图纸单独保存后尚未提交、多少图纸暂停记录 |
| versions | 最近的整套节点有哪些，回退时用的原节点是什么 |
| sheets --project p0001 | 第一个节点引用了哪些单图版本和 SHA-256。省略节点号则附当前已记录的单图状态 |
| diff --before p0001 --after p0002 | 哪些图变了。content 表示内容变化，record 表示版本记录变了而内容相同 |
| links --sheet S1 --handle A1 | 这张图上的 A1 曾和谁关联，后来由哪个操作替代或撤销 |
| links --inherited | 哪些原确认来自主稿，包括被副本撤销或替代过的记录 |

列表默认每页 8 行，可用 --limit 1 到 20 和 --offset 翻页。NextOffset 为空时已到最后一页。图名只在 sheets 加 --names 时显示。S1 等别名限本次清单内使用。句柄必须带所属图纸。关联按继承记录在前、本地记录在后的顺序倒序查询。current 是导出时证据适用于两份已提交文件，stale 需要复核，superseded 表示已被重新确认替代，revoked 代表曾登记但已撤销，revocation 指撤销操作本身。Target 可追到被替代或撤销的原 ID。继承的重新确认可以指向留在主稿历史里的旧 ID。

## 证据与边界

- 所有查询均返回 SnapshotOnly 和 Baseline。ProjectId 与 LinkHead 分别对应整套节点和本地关联头，同一节点可以有多次关联操作。Origin 是副本起点，SeedId、SourceSeries 和 SourceHeadId 固定建立副本时的来源。Historical 表示从历史节点建立而未继承，Skipped 是跳过的待核数量。旧副本可能没有来源清单。
- 导出清单格式为 plotnib/project-index/1，以 ASCII 转义的 JSON 直接送到标准输入。Sheets 含别名、图名、当前记录摘要与状态，Projects 含整套节点和所引用的单图版本，Events 保留本地确认、重新确认、撤销和原始继承记录。没有路径、备注、原始观测、图元数据、DWG 或全部单图保存历史。图纸另有未提交保存时以当前 RecordedId 与最后一个整套节点比较得出，即使内容相同也会提示。
- 建库只接受本机可信导出器的输出。ManifestSha256 对去掉末尾换行的清单字节计算，CacheId 对 SQLite 文件字节计算。二者用来识别快照或发现损坏，无法证明来源可信。不要接收他人给出的数据库或清单作为项目依据。缓存含图名、时间、摘要及句柄，应按项目资料保管。默认无联网行为。
- 缓存固定在 %LOCALAPPDATA%\PlotNib\project-index-v1 下，文件名为 CacheId 加 .sqlite3。查询只接受 64 位十六进制缓存编号，不接受 SQL、文件路径或 URI。工具核对本机目录、普通文件、摘要和表结构，在内存中以只读方式查询。写入使用新的临时文件，发布时不覆盖同名文件。同一快照可复用已有缓存。不同快照会占用额外空间，没有自动清理。确认不再需要某一缓存后，可按编号移除其对应文件。若同名文件来源不明，请先核实，工具不会替你覆盖它。
- 单次上限为 12 万个整套节点与单图的引用、5 万项事件、64 MiB 清单和 128 MiB 索引。每次查询都将完整缓存核验并载入内存。该版本适用于小中型本地项目。缓存不会随 CAD 保存自动更新，无法判断尚未落盘或导出后发生的编辑。要继续修改时重新导出，在 CAD 内复核实际项目、图纸与关联头。

## 回归测试

从插件源码根目录运行以下命令。测试仅在新临时目录生成合成图纸字节和私有缓存。若 Windows 阻止创建硬链接，该项单列为 SKIP，不计入通过数。

~~~powershell
& '.\tests\index\run.ps1' -Python 'python'
~~~
