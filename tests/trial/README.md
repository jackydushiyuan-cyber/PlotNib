# 批量试改协议与并发复查

使用[命令行工具](../../tools/trial/README.md)可以把几份单图提案组成一个 JSON 文件。下面的摘要为示例，实际值须取自当前主稿的整套节点和对应图纸。

```json
{
  "format": "plotnib/trial/1",
  "project": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "title": "核对首层标记",
  "drawings": [
    {
      "sheet": "plan.dwg",
      "plan": {
        "format": "plotnib/1",
        "base": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        "title": "移动一处标记",
        "operations": [
          {"op": "move", "handle": "2A", "by": [100, 0]}
        ]
      }
    }
  ]
}
```

## 读取和核对

- `TrialPlan.Read(path)` 从一次打开的文件中读取内容。`TrialPlan.Parse(bytes)` 接受同样的 UTF-8 数据，允许首部 BOM，整个文件最多 1 MiB。解析只接受一个完整 JSON 对象，字段名解码后判重。
- `Project` 是主稿整套节点 ID，`Items[i].Plan.Base` 是该图的 DWG 内容摘要。两者都由 64 个小写十六进制字符组成。批量提案只允许已有图纸。原单图 `Proposal.Parse` 仍可接受用于新图的 `NEW`。
- 每批选择 1 至 32 张图，总共最多 500 个操作。项目标题和单图标题分别最多 140、100 个 UTF-16 代码单元。图名最多 180 个代码单元，只能是简单 DWG 文件名，按项目规则忽略大小写判重。清单不能指定目录、副本名称、任意命令或授权。
- 单图操作复用 `plotnib/1` 校验器。句柄只在所属图纸内判重。同一图元可在修改前复制，修改后不可再次复制或修改。不同图纸可以有相同的内容摘要或句柄。
- `trial.Check(head)` 接受从项目存储读取的当前主稿节点，核对节点 ID、每个目标的唯一性和内容摘要。目标可以是整套图纸的子集。项目已换版时，即使目标图纸内容未变，也要重新取得基线。

这些接口只读取数据。宿主还须确认用户选中的本地文件、主稿最新状态、未保存改动、图元与图层是否支持操作，并在发布副本前再次核查。通过解析本身不会创建副本、写入 DWG 或授权合入。

## 复验试改协议

在插件根目录打开 Windows PowerShell。以下步骤使用 .NET Framework 4.x 的 64 位编译器和合成数据，无需安装插件或启动 AutoCAD。请使用支持 Windows 文件共享锁和同卷替换的本地临时目录，并为全套测试预留约 150 MiB 空间。不需要提供任何项目路径或真实图纸。

```powershell
$out = Join-Path $env:TEMP ('dwg-trial-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$parts = 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees','ObjectLinks','InheritedLinks','Proposal','TrialPlan'
$files = foreach ($part in $parts) { Join-Path 'src' ($part + '.cs') }
$exe = Join-Path $out 'TrialPlanTests.exe'
& $csc /nologo /langversion:5 /codepage:65001 /platform:x64 /target:exe /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll "/out:$exe" @files tests\trial\TrialPlanTests.cs
if ($LASTEXITCODE) { throw 'Compilation failed' }
& $exe
if ($LASTEXITCODE) { throw 'Trial checks failed' }
```

成功时应输出 `PASS` 和检查数量。测试涵盖十种单图操作、主稿换版、选中副本、缺少图纸、文件名大小写、Unicode 转义、重复键、畸形输入以及数量和字节上限。解析器接受的操作还要经过 CAD 绘图器的能力检查。举例来说，协议可以描述插块，当前试改绘图器会拒绝插块。

## 核对跨语言传输

在同一目录运行以下命令。需要 Windows、.NET Framework 4.x 和 Python 3.10 或更高版本，无需第三方 Python 包。

```powershell
python -I -B -X utf8 tests\trial\test_cli.py
if ($LASTEXITCODE) { throw 'CLI checks failed' }
python -I -B -X utf8 tests\trial\interop\check.py
if ($LASTEXITCODE) { throw 'Interop checks failed' }
```

第一组检查命令行工具的生成规则。第二组在临时目录编译 `interop/Probe.cs`，实际运行命令行工具生成提案，由 C# 解析并核对目标图纸、句柄、坐标、图层、文字及操作顺序。样本包括中文和补充平面字符、重复复制后平移、32 张图共 500 项操作，以及实际内容恰好 1 MiB 和再多 1 字节的清单。

命令行只忽略 ASCII 字母的大小写。非 ASCII 字符请按基线中的写法输入。测试另用 `σ` 与 `Σ` 等别名核对命令行的保守拒绝和 .NET Framework 项目比较器的区别。测试程序只接受自建的合成基线，不用于核验真实工程来源。

## 复查副本发布与合并确认

在完成第一步的同一个 PowerShell 窗口中继续运行。这里沿用 `$files`、`$csc` 和 `$out`。两个程序分别编译，各自创建独立临时项目。带有 DWG 扩展名的测试文件只含模拟文件头和数据，不能作为真实图纸使用。

```powershell
$storeFiles = $files + (Join-Path 'src' 'TrialStore.cs')
foreach ($name in 'ReceiveAudit','TrialAudit') {
    $source = Join-Path 'tests\trial\audit' ($name + '.cs')
    $exe = Join-Path $out ($name + '.exe')
    & $csc /nologo /langversion:5 /codepage:65001 /platform:x64 /target:exe /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll "/out:$exe" @storeFiles $source
    if ($LASTEXITCODE) { throw "$name compilation failed" }
    & $exe
    if ($LASTEXITCODE) { throw "$name checks failed" }
}
```

### 合并前的最后核对

`ReceiveAudit` 调用生产代码 `TreeLink.Receive`，用计数回调代替实际 CAD 写入。主稿和副本都要分别通过以下测试。

- 从用户查看差异到确认期间，整套项目另有提交、当前图单独保存、文件被外部改写或历史记录被停用时，写入回调应执行零次。
- 只回退另一张图，在写入回退决定后模拟中断。即使当前图内容完全相同，存在待恢复事务时也要阻止接收。恢复完成后旧选择仍然失效，重新查看最新版本才可继续。
- 正常确认只执行一次回调。并发提交应等待回调结束，回调异常时两边的写入锁也应释放。

### 副本发布前的并发写入

`TrialAudit` 在最后一次复核主稿后，使用项目存储已有的事务测试接口启动另一线程模拟同时保存。正常场景应发布可核对的 `p0002`。出现额外目录及未列入清单的文件时，不能把它们带入可见副本。

| 日志场景 | 模拟动作 | 如何判断 |
| --- | --- | --- |
| `late` | 最后核对主稿时写入副本图纸 | 写入被阻止，或变化后的副本未发布。可见图纸必须与提交摘要一致 |
| `metadata` | 同时停用副本图纸的历史记录 | 可见副本仍应启用历史，失效的副本不应发布 |
| `master` | 核对到最后一张图时再次保存已查过的主图 | 保存成功时应保留外部写入，停止发布旧基线副本 |

核对三个场景均有 `raced=True`，并且末行显示 `Trial audit defects 0`。并发写入由固定的核验步骤触发，无需依赖文件大小和磁盘读取速度。失败时可按输出的临时目录检查保留现场，名称以 `.dt-` 开头的目录不能当作已发布副本。

测试验证的是本地存储和合并前的决策，不覆盖真实窗口、AutoCAD 图元事务和多机同步。主稿最后一轮通过文件长度与修改时间发现普通外部保存。若外部程序刻意保留相同长度和时间，或在最后检查完成后继续写入，这项检查无法保证发现变化。
