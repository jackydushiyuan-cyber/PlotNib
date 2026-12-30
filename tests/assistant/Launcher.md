# 便携会审入口的离线验收

在 Windows 上使用 .NET Framework 4.x 自带的 x64 C# 编译器。打开 Windows PowerShell 5.1，进入源码根目录，选择一个已存在、路径较短的独立测试目录，再执行下列命令。

```powershell
.\tests\assistant\launcher.ps1 -OutParent D:\Temp -Draw
```

脚本会在测试目录中新建一个随机子目录，编译图形程序、独立测试和便携包探针，只运行独立测试。可省略 `-Draw` 来跳过隐藏窗口截图。测试生成的图像包含本机测试路径，请留在本地。程序不会启动真实 Python、助手、CAD 或外部模型，也不会询问登录、设置项目受信任状态或修改剪贴板。验证实际便携包时另见 [便携包探针](LauncherProbe.md)。

## 默认流程

首次打开时选中“通用文件”，可直接留空助手 ID。创建后只将工作区的 `handoff.json` 连同“复制会审”或“复制试改”的请求交给一个助手。选区和意见可能涉及项目内容，交付前应先检查。试改还需要补充允许处理的意见编号和目标。`mcp-stdio.json` 包含本机路径，仅供需要手工接入工具的用户本地配置。

自定义 ID 应以小写英文字母开头，全长 1 至 32 位，只含小写英文字母、数字、下划线和短横线。留空使用 `generic`。`prototype`、`constructor` 为保留字。若要配置单个 agy 或 Codex，直接选择对应入口。只有主动选择“交叉审阅”才会生成两套配置，不能通过输入 ID `both` 切换。

## 覆盖范围

- 在临时子目录中复制测试程序自身来模拟准备器。模拟程序严格核对所有命令行参数，覆盖默认通用、自定义 ID、单独使用 agy 或 Codex 及可选交叉审阅。路径包含中文、空格、单引号、括号与 `&`。
- 检查保留字、长度、大小写、控制字符与末尾换行。准备器返回的助手 ID 必须与选择相同。通用模式还要求 `handoff.json` 存在、非空且不是重解析点。
- 验证 HTML 对应的同名 JSON、重复输入、缺失文件夹、过长输入、异常退出、过长日志、额外输出、目录名不符和返回其他位置。模拟程序还会延迟返回，检查界面是否仍可响应及重复点击是否被禁止。
- 隐藏窗口通过标准 WinForms 消息循环运行。核对默认尺寸、最小尺寸、15 磅字号、放大窗口、中文错误、成功提示和更换输入后的状态。切换助手、修改 ID 或输入文件时，旧结果必须失效。核对“复制会审”和“复制试改”引用的文件或工具、模板和规则。测试不会打开资源管理器、操作文件选择器或写入剪贴板。

## 打包入口

在源码根目录执行以下编译命令。请将输出 EXE 放在便携包根目录，使其可以找到同包的 `runtime\python.exe` 和 `tools\assistant\prepare.py`。测试目录中的 `runtime\python.exe` 是协议模拟程序，切勿将其加入发行包。

```powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /utf8output /optimize+ /platform:x64 /target:winexe /reference:System.Runtime.Serialization.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /out:PlotNibAssistant.exe .\tools\assistant\Launcher.cs
```

入口只接收本机绝对盘符路径。路径超过当前 .NET Framework 的限制时，建议换到较短的目录。每次点击创建都会在独立的后台进程中调用本机准备器，最长等待 120 秒。图形入口会检查准备器返回的文件夹是否存在、是否为指定父目录下的直接子目录、名称是否为 `PlotNib-` 后跟 16 个小写十六进制字符，并拒绝指向其他位置的重解析点。打开目录前会再次检查。真实便携包仍需单独验证内置解释器、准备器和助手客户端。
