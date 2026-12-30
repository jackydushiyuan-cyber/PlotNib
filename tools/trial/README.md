# 组装多图试改清单

这条命令让外部 AI 或本机用户把选定的单图修改方案打包成一份 `plotnib/trial/1` JSON。需要 Python 3.10 或更高版本，仅使用标准库。工具仅读取命令行明确指定的本地 JSON，只向标准输出返回一份 JSON。它不打开 DWG，不扫描工程目录，不运行 CAD 或外部命令，也不创建、覆盖或合并任何图纸。

**基线只用来核对版本和图名。** 拥有基线、知道摘要或成功组装试改包均不授予写入主稿的权限。

## 选择和核对

先在 CAD 的项目主稿中用 `DWGWTBASE` 导出当前基线。把需要修改的每张图各自的 `plotnib/1` 方案保存为 UTF-8 JSON。下面在插件根目录运行，文件名可替换为你自己的本地 JSON 和基线中登记的图名。

```powershell
$tool = '.\tools\trial\trial.py'
python -I -B -X utf8 $tool inspect --base .\base.json
python -I -B -X utf8 $tool inspect --base .\base.json --sheet plan.dwg
```

第一条只返回项目摘要、项目编号、图纸数量和只读状态。第二条增加选中图纸的登记名称 `sheet` 和对应摘要 `base`。两者都不列出未选择的图纸或本机路径。已有计划的 `base` 必须与该图的摘要相同。若版本已变化，应重新取得图纸证据并核对修改意图，不能仅替换摘要。

## 打包

```powershell
$tool = '.\tools\trial\trial.py'
$trial = python -I -B -X utf8 $tool make --base .\base.json --title '门窗试改' --drawing plan.dwg .\plan.json --drawing front.dwg .\front.json
if ($LASTEXITCODE -ne 0) { throw $trial }
$summary = $trial | ConvertFrom-Json
$summary.title
$summary.drawings | ForEach-Object { $_.sheet + '  ' + $_.plan.operations.Count }
```

按需重复 `--drawing 图名 单图方案路径`。输出保留选择顺序、登记图名和单图 JSON 数据，根对象只含 `format`、`project`、`title`、`drawings`。每张选中的图只含 `sheet` 和 `plan`。打包不自动增加操作，也不会输出基线里的其他图纸。

### 可选保存步骤

Windows PowerShell 5.1 的 `>` 可能写成 UTF-16LE。程序使用标准 JSON Unicode 转义保留中文标题、图名、图层与文字，整行都是 ASCII 字符。这组字节也符合 UTF-8。可在上一步成功后直接保存原始字符串。以下 PowerShell 示例通过 `CreateNew` 防止覆盖文件，不添加 BOM 或换行。

```powershell
$ErrorActionPreference = 'Stop'
if (($trial | ConvertFrom-Json).format -ne 'plotnib/trial/1') { throw '请先成功生成试改清单' }
$bytes = [Text.Encoding]::ASCII.GetBytes($trial)
$file = [IO.File]::Open((Join-Path (Get-Location).Path 'trial.json'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try { $file.Write($bytes, 0, $bytes.Length) } finally { $file.Dispose() }
```

查看用的 `ConvertFrom-Json` 结果不必再序列化，以免旧版 PowerShell 改变嵌套数组、精度或编码。退出码 0 表示成功。退出码 2 时标准输出是一份 `plotnib/trial-error/1` 错误，整批拒绝，不返回部分清单。使用 `--help` 查看 JSON 命令摘要。

## 交给 CAD 前的检查范围

| 检查项 | 规则 |
| --- | --- |
| 文件 | 每个输入和输出最多 1 MiB，普通本地 `.json`，允许输入带单个 UTF-8 BOM。拒绝网络路径、链接、路径中的 `..`、重复字段、额外字段和非有限数字。 |
| 项目 | `plotnib/trial-base/1` 含 `project`、`code`、`drawings`。项目与单图摘要为 64 位小写十六进制。项目编号例如 `p0001`。基线限 1 至 500 张图，每张含 `sheet` 和 `base`。 |
| 图纸 | 只接受已在基线中登记的普通 DWG 文件名。ASCII 字母忽略大小写并去重，其他字符请照录基线原名，最长 180 个 UTF-16 代码单元。每份试改清单选 1 至 32 张。拒绝 `NEW`。 |
| 标题 | 试改标题最多 140 个 UTF-16 代码单元。单图标题最多 100 个。拒绝空标题、两端空白、控制字符和方向控制符。 |
| 操作 | 总计 1 至 500 项，每张至少 1 项。支持 `line`、`polyline`、`arc`、`circle`、`text`、`insert`、`move`、`copy`、`setText`、`setLayer`。在同一张图里，复制可以多次但须先于原位修改。同一图元最多原位修改一次。 |

工具只能确认图纸登记在所给的参考版本，以及操作格式和数值满足本地预检。它无法知道主稿是否已有新提交，也无法判定图元是否仍存在、图层是否锁定或块是否可用。遇到 `sheet_not_in_base` 时请逐字核对基线原名。回到 CAD 后用 `DWGWTAPPLY` 交给宿主。宿主还会按 .NET 的规则复查同名图纸、核对当前主稿与各图版本，由 `TrialPlan`、`Proposal` 和图元检查决定能否在独立工作副本中试改。合入主稿需要另行确认。

## 测试

```powershell
python -I -B -X utf8 .\tests\trial\test_cli.py
```

测试只使用临时合成 JSON，覆盖 10 类操作、大小写与句柄去重、中文标题、版本不符、输入上限、最终字节大小和隐私。另见源码包中的 `tests/trial/README.md`，其中有 C# 解析与项目基线测试。
