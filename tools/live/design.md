# 从任务书走到归档

新目录默认进入[通用设计与模型温度](models.md)。先确认任务边界与依据，通过 `explore` 生成备选，用户确认参数后用 `plan` 取得同一版设计任务单。计划可由不同客户端接续。绘图工具跟随实际专业和交付要求选择。

五层行政办公楼课设请先看[房建五图操作与核验](../../skills/plotnib/references/course.md)。在初始页面展开「选用模板」，选择「使用房建五图」，用 `course-plan` 导出核准参数、`DWGCOURSE` 创建兼容草图、`course-scan` 核对实物、`course-pack` 核对六文件归档。以下通用流程的六跨示例和普通附件登记规则另行适用。

建筑项目采用[天正优先流程](native-guide.md)。先核对所有构件类别。二维示例与天正源图分别保存，原生预检、试绘、重开和正式登记分别核实。

设计页适合新建方案。已有图纸需要局部试改时，直接在会审页选对象。两页独立工作，退回设计步骤不会撤销 CAD 中的操作。

## 打开本机项目

双击 PlotNib.exe 选择「开始新设计」，或在直连会审页点「设计流程」。运行 `live.py` 时指定的 `--store` 就是下面的项目目录，默认在工程下的 `PlotNib协作`。每个项目使用单独的可信本地目录。还没有 DWG 时，可以单独启动设计页。以下命令在 PlotNib 目录运行，使用 Python 3.10 或更新版本。

```powershell
$project = ".\新项目"
$design = "tools/live/design.py"
python -I -B -X utf8 $design --root $project serve
```

在浏览器打开输出的本机地址。独立服务持续两小时，可按 Ctrl+C 结束。重新启动后沿用该目录的记录。独立服务只提供本地流程。需要网页连接助手时请从启动器进入。要在空目录演练旧版办公楼示例，可把 `--office-demo` 放在 `serve` 前。`sample` 默认返回通用问卷，`--office-demo sample` 返回该教学示例。

## 助手准备问卷与规范

直连会审服务发现可用外部助手后，在「规范与任务书」页展开「让 AI 根据项目简述生成问题」。填写脱敏简述，选择客户端，核对发送范围，勾选同意并点击「发送简述并生成问题」。简述和提问要求可能发送到外部云服务，不会自动附上图纸。二次确认后才发出请求。生成成功时新问卷替换本版问题和依据，已保存的旧版保留，未保存的设置会丢失。新依据一律待核。需保留的项目条件请写入简述。客户端不可用或使用独立服务时不显示此入口。

助手先读取 `status --brief` 获取进度，按需查看完整状态，每次写入都带上刚读到的 `revision`。下列数字演示连续操作。用户如果已修改记录，应重新读取和核对，不能直接换个版本号重试。

```powershell
python -I -B -X utf8 $design --root $project status --brief
python -I -B -X utf8 $design --root $project generate --rev 0 --client codex --send 需求简述.txt
python -I -B -X utf8 $design --root $project search --rev 1 --catalog 规范项目.json --keyword 窗宽
```

- 优先用 `refs --match 关键词 --brief` 查看本机资料。有缺口时按[检索说明](../../skills/plotnib/references/lookup.md)选站检索。只有明确选中的参考才随当前请求发送，引用保存在项目中，仍须核实。
- `generate` 仅在用户同意后运行。指定的 UTF-8 纯文本简述和问题生成要求会交给所选客户端，可能发送到云端。先移除姓名、路径和不必要的项目资料。简述最多 16000 字。可选 `codex`、`agy`，或加 `--profiles 可信适配器.json` 使用本人配置的程序。自定义客户端通过标准输入接收 `brief` 与 `instructions`，只在用户选择时附带 `unverified`。可直接返回 `{"title":"项目名称","questions":[{"label":"还有哪些现场条件？"}]}`。选择题增加字符串数组 `options`，无问题时 `questions` 留空数组。完整问卷仍可用。
- 已有模型能直接写问卷时，改用 `schema --rev 0 问卷.json`。文件名也可用 `-` 从标准输入读取。它会替换本版问题和依据，重置全部核实状态。上版内容保留在历史中。只允许在第一步执行。
- `search` 在本地规范工作台导出的 `spec-project/1` 中检索已启用来源的标题、文号、条号、正文及规则。匹配项携带库文件摘要和条目 ID，初始状态一律待核。用更具体的关键词缩小范围。原文只显示摘要时需回查原文。搜索不会联网查新、自动认定适用或把区间规则转换为某个设计取值。
- `sample` 输出完整的 `plotnib/questions/1` 示例。问卷包括标题 `title`、依据 `sources` 和问题 `questions`，后两者各 1 至 64 条，编号互不重复。总计不超过 256 KiB。可直接交给其他模型参照生成。不要让模型生成页面代码。

每条依据有 `id`、`group`（项目或规范，旧课设使用课设或规范）、`title`、`reference`、`note` 和 `priority`（0 到 100）。可用 `suggests` 把参数编号映射到明确的候选值。核实状态由用户选择。只有已核实且适用的建议参与取值，高优先级在前，同级冲突由用户选。冲突与偏离仍进入记录。强制要求须回查，不得通过排序免除。

问题支持以下类型。所有问题都有 `id`、`type`、`label`、`default`，可加 `hint`。

| 类型 | 其他字段 |
|---|---|
| choice | options 中有 2 到 24 项，每项包含 label 与 value，值可为文字、布尔值或整数 |
| number | min、max 为整数，可加整数步长 step 和单位 unit |
| text | 最多 1000 字。允许留空时设 optional 为 true |

## 确认与交付

1. 用户核实依据并确认参数。助手读取 `status` 中的 `answers`、`conflicts`、`holds` 和 `notes`。未核项允许草稿继续。
2. 助手通过获授权的生图工具准备参考图，执行 `image --rev N 方案.png`。只接受本机 PNG，最大 8 MiB、2500 万像素。用户核对图片并确认。选择「退回给助手修改」会记录 `request`，需要助手读到后提交新版。页面本身不启动生图模型。
3. 助手用已确认的参数创建独立 CAD 副本。教学模板的六个字段全部匹配时，可用 `office --rev N` 输出 `plotnib/office-brief/2`，交给 DWGOFFICE。这个出口只传几何参数，完整依据和争议保留在项目里。自定义问卷请按实际专业工具绘图。
4. 助手运行 `cad --rev N 图一.dwg 图二.dwg` 登记已保存的独立文件。网页展示名称、大小和 SHA-256。由用户在 CAD 中核实文件后确认。登记不会启动绘图，也无法凭文件头验证图形。
5. 用 `audit --rev N 校核.json` 导入数组。按 `status` 中的 `groups` 分组，每组至少一条记录。每条包含 `group`、`title`、`status`（通过、未通过、待核）、`evidence`。报告要与刚才登记的副本一致。用户核查结果后，记录本轮会审结论。需要修改时先退回工作副本，再重新校核。
6. 用 `delivery --rev N 图一.dwg 合订.pdf 成果.zip` 登记交付清单。直接列出的 DWG 必须与已校核副本同名且摘要一致。PDF 和 ZIP 只记录摘要，需另行检查内容。用户最终确认后记录归档。示例、未核、未通过、未解决的分歧或会审问题会保留草稿标记。流程记录不能证明规范合规。

等待材料的页面会定期检查本机更新，也可手动刷新。点击左侧已完成步骤可退回修改，后续确认失效。历史及效果图保留在本机 `design.sqlite3`，外部 CAD、PDF 和压缩包仍需单独备份。`status --rev N` 可查看旧记录。浏览器与 CLI 使用同一目录，无需人工复制 JSON。助手可在其他客户端通过 `status` 接续。不要将数据库、服务地址或项目路径上传到公共仓库。

## 验证

运行 `python -I -B -X utf8 tests/live_design.py`。安装 Playwright 和 Chromium 时还可运行 `node tests/live_design.cjs`。可设置 `DWG_PYTHON` 和 `DWG_BROWSER`。浏览器测试用临时文件头演练流程，真实 CAD 的重开与图面检查由独立测试完成。
