# 解压后验证便携会审入口

使用自己编译或已核实来源的便携包、配套的匿名快照和意见副本、较短的本机测试路径。探针会将提供的 EXE 加载到测试进程，调用其隐藏窗体并运行同包的 Python 和本地准备器。请勿传入陌生来源的程序或私人图纸。无需登录或接入模型。

在 Windows PowerShell 5.1 中进入源码根目录，选择一个既有测试父目录，按实际路径替换示例中的四个参数。便携包本身无需重新编译。也可直接使用 [离线验收](Launcher.md) 编译出的 `LauncherProbe.exe`，传入相同的四个参数。

```powershell
$parent = 'D:\Temp'
$exe = 'D:\Temp\Portable\PlotNibAssistant.exe'
$view = 'D:\Temp\sample\view.json'
$notes = 'D:\Temp\sample\comments.json'
$probe = Join-Path $parent ('LauncherProbe-' + [Guid]::NewGuid().ToString('N') + '.exe')
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /utf8output /optimize+ /platform:x64 /target:exe /r:System.Runtime.Serialization.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$probe" .\tests\assistant\LauncherProbe.cs
if ($LASTEXITCODE) { throw '探针编译失败。' }
& $probe $exe $view $notes $parent
if ($LASTEXITCODE) { throw '便携包验收失败。' }
```

测试在父目录中新建 `dt-probe-…` 子目录，复制匿名输入，使用独立的临时用户目录，并将子进程的 PATH 收窄为 Windows 系统目录。只在测试进程中覆盖环境变量。测试目录保留本机绝对路径和输入副本，不应随源码包分发。

- 依次用默认通用、自定义 ID `review_7-a`、仅 agy、仅 Codex 和显式交叉审阅创建五个工作区。第一组选择一个与快照同名的 HTML。验证意见数、选区对象数、输出路径和复制请求中的模板名称，比较五个选区的 SHA-256。
- 通用工作区应恰有六个文件，不写入原生客户端配置目录。核对 `handoff.json` 内嵌的完整选区、规则、说明及两种模板，确认不含准备器或工作区路径。另行检查 `mcp-stdio.json` 中可选的本机命令与参数，不执行该文件中的命令。
- 逐一检查客户端对应的回复和试改模板，核对助手 ID、快照和意见文件的原始字节摘要。使用内置客户端入口时，还核对所选配置中的解释器、读取器、选区包、摘要及两项工具。未选中的客户端不应生成配置或模板。
- 给测试用快照副本末尾追加换行，验证界面提示版本不匹配、禁用打开及复制按钮，且没有新增工作区或残留临时文件。
- 本探针覆盖程序生成流程，不操作文件选择器、资源管理器或剪贴板，不测试客户端信任、登录和模型对话。若入口类名、内部控件名或界面文字变化，请同步更新探针。
