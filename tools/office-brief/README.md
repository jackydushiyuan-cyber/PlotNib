# 从五层办公楼示例开始选参

外部 AI 和人可以用同一组命令查看尺寸范围、指定窗宽依据、预演冲突，并把六字段参数交给网页或 CAD 导入器。命令行仅需 Python 3.10 或更高版本，使用标准库。保留相邻的 [design-review](../design-review/review.py) 和 [window-review](../window-review/bridge.py) 两个目录。

工具仅读取指定的本地 JSON 和明确传入的标准输入，一次向标准输出返回一行 JSON。它不访问 DWG、不写文件、不联网、不下载模型，也不执行规范项目中的文本。输出省略本机路径、项目名称、条文原文和网址。只有下方主动执行的 PowerShell 保存示例会新建一个参数文件。

**[合成项目](../../tests/design/project.json) 中的来源、条件和优先级全为虚构测试数据。这里的尺寸选项仅用于演示，不能据此认定工程或课程设计合格。**

## 在插件根目录复制一行试用

在 Windows PowerShell 5.1 或 PowerShell 7 打开插件根目录，确认 `python` 指向已安装的 Python 3.10+。下面这行不产生文件。它选中合成工程条件，按窗宽 2100、层高 3360、门厅退距 900 毫米生成参数，随即从管道读回检查。

```powershell
& { $t = '.\tools\office-brief\brief.py'; $p = '.\tests\design\project.json'; $j = python -I -B -X utf8 $t make --project $p --entry test_engineering --width 2100 --height 3360 --setback 900; if ($LASTEXITCODE -ne 0) { throw $j }; $j | python -I -B -X utf8 $t check --brief - --project $p }
```

预期返回 `state=draft`、`windowWidth=2100`，其中 `engineeringAssessment` 和 `courseAssessment` 均为 `not_assessed`。若本机命令为 `python3`，请把示例里的 `python` 改为 `python3`。

## 从查看条件到生成草图

```powershell
$tool = '.\tools\office-brief\brief.py'
$project = '.\tests\design\project.json'
python -I -B -X utf8 $tool choices
$view = python -I -B -X utf8 $tool choices --project $project
if ($LASTEXITCODE -ne 0) { throw $view }
$view
$sha = ($view | ConvertFrom-Json).sourceSha256

python -I -B -X utf8 $tool preview --project $project --expect-sha256 $sha --entry test_course --entry test_engineering
$draft = python -I -B -X utf8 $tool make --project $project --expect-sha256 $sha --entry test_course --entry test_engineering --width 1500 --height 3600 --setback 1500
if ($LASTEXITCODE -ne 0) { throw $draft }
$draft
$draft | python -I -B -X utf8 $tool check --brief - --project $project
$LASTEXITCODE
```

样例中，课设的 5 级条件要求 1500，工程的 4 级条件要求至少 1600。预演返回 `allowed=[1500]` 和 `conflicts=[{"Higher":"test_course","Lower":"test_engineering"}]`。生成的参数保留两条依据。检查结果为 `pending`，退出码 5，`unmet.engineering` 仍列出 `test_engineering`，不因低优先级或较高等级的课设条件被忽略。

手动选择三个尺寸时也可单独运行以下命令。第二条读取[同一组示例参数](../../tests/brief/office-manual.json)。

```powershell
python -I -B -X utf8 .\tools\office-brief\brief.py make --width 2100 --height 3360 --setback 900
python -I -B -X utf8 .\tools\office-brief\brief.py check --brief .\tests\brief\office-manual.json
```

### 保存给 CAD 或网页使用

Windows PowerShell 5.1 对原生命令使用 `>` 或默认的 `Out-File` 可能写成 UTF-16LE。导入器要求 UTF-8。成功生成的六字段 JSON 仅包含 ASCII 字符，显式以 ASCII 写入即可得到同样的 UTF-8 字节。请保留原始字符串，先检查退出码，再保存。下方代码禁止覆盖同名文件。

```powershell
$ErrorActionPreference = 'Stop'
$tool = '.\tools\office-brief\brief.py'
$draft = python -I -B -X utf8 $tool make --width 2100 --height 3360 --setback 900
if ($LASTEXITCODE -ne 0) { throw $draft }
$draft | Out-File -LiteralPath '.\draft.json' -NoClobber -Encoding ascii -Width 32768
python -I -B -X utf8 $tool check --brief '.\draft.json'
```

## 面向 AI 客户端的接口

| 命令 | 输入及结果 |
| --- | --- |
| `choices` | 不附项目即可查看 `domain`、`unit`、`combinations`。附 `--project FILE.json` 后增加原始字节摘要、已核条目 `entries`、`eligibleCount`、`excludedCount`、`nextOffset`。每页至多 64 条，继续时把非空的 `nextOffset` 传给 `--offset`，同时核对各页摘要相同。 |
| `preview` | 指定 `--project` 和 1 至 32 个不重复的 `--entry ID`。返回所选条目 `selected`、草图采用项 `accepted`、候选窗宽 `allowed`、冲突双方 `conflicts` 和问题 `issues`。同级互斥或无可选窗宽时返回空数组并保持待核。 |
| `make` | 必须显式传入 `--width`、`--height`、`--setback`。手选不附项目，按条件选取时同时传入项目与条目标识，所选窗宽必须在可选集合内。仅退出码 0 时输出下列六字段。 |
| `check` | 指定 `--brief FILE.json` 或 `--brief -`，有来源时加上原始 `--project`。手选为 `manual`，证据匹配且没有冲突时为 `draft`。缺失来源、摘要变化、所选条目失效、条件未满足或有冲突均为 `pending`。依据无法核实时不返回新候选或条件判定。 |
| `--help` | 输出一份机器可读的命令摘要。 |

`preview` 和带来源的 `make` 支持 `--expect-sha256`。建议在首次选取条目后固定 `choices` 返回的摘要，避免 AI 对话期间来源文件变更后沿用先前意图。省略时以本次实际读取的项目为准。同一项目即使只改换行，摘要也会改变。摘要只用于比对原始文件，不能证明签发人、时效和真实适用范围。

```json
{"format":"plotnib/office-brief/1","windowWidth":2100,"floorHeight":3360,"lobbySetback":900,"sourceSha256":null,"entries":[]}
```

- 窗宽为 1500 到 2100，每档 100。层高为 3360、3600 或 3840。门厅退距为 900 到 1800，每档 100。三者共 210 种组合，单位均为毫米。只接受整数，不接收小数、科学计数法或数字字符串，不进行舍入。
- 参数文件最多 32768 字节，支持单个 UTF-8 BOM。六字段必须齐全，禁止额外字段、重复键和路径。`sourceSha256` 为 64 位小写十六进制或 `null`。无来源时 `entries` 必须为空。条目标识以 ASCII 字母开头，之后可含字母、数字、下划线和短横线，最长 80 字符，遵循工作台保留字限制。
- 工作台使用完整 `spec-project/1` 导出文件，最大 24 MiB。请使用普通本地 JSON 文件，避免网络路径、链接或含 `..` 的路径。只使用可执行的 `window_width_mm` 自定义条件，单位 `mm`，运算符 `eq`、`min`、`max`。来源须启用并标记为已核实，条目须已核实且分类明确。未核 AI 候选不会成为可选项。工具不从备注、模板值或正文自行提取规则。
- `entries` 的条目摘要包含 `source`、`entry`、`priority`、`track`、`mandatory`、`op`、`value`。优先级从 5 到 1，条目等级优先于来源。课设为 `course`，工程为 `code`。相容条件取交集，高低冲突保留 `Higher` 与 `Lower`，同级冲突列出 `Tie`。
- 未满足的草图条件列在 `unmet.course` 与 `unmet.engineering`。层高与退距仅按示例域核对。没有 CAD 实测值时，工具不发布工程或课设的通过结论。需要实测核查时使用[跨图审阅流程](../design-review/README.md)，另行确认对应窗、图纸版本和适用条目。
- 退出码 0 表示命令完成，2 表示参数、文件或条目无效，5 表示待核。错误和待核响应都是独立 JSON，不可当作草图参数保存。命令行不会将输入中的文件名、路径或原文拼入错误信息。

## 本地测试

```powershell
python -I -B -X utf8 .\tests\brief\test_cli.py
```

测试使用合成项目和独立临时文件。安装 Node.js 后还会比对网页的读取与优先级逻辑。Windows 上如有 .NET Framework 编译器和 Windows PowerShell 5.1，还会分别检查 C# 读取与规范化字节，以及管道和 ASCII 保存。缺少对应测试环境时会显示跳过。运行选参工具本身不需要这些测试依赖。
