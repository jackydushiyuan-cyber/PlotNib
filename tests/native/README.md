# 天正与专业代理回归

在 Windows x64、AutoCAD 2024、.NET Framework 4.x 和 Python 3.10 以上的环境运行。测试仅打开独立的 AutoCAD Core Console 进程。临时命令单独编译，不安装到 AutoCAD，不需要修改信任设置。

从源码根目录执行。下面的路径仅作示例，输出目录需已存在。

~~~powershell
$acad = 'C:\Program Files\Autodesk\AutoCAD 2024'
$blank = Join-Path $HOME 'AppData\Local\Autodesk\AutoCAD 2024\R24.3\chs\Template\acadiso.dwt'
python -I -B -X utf8 tests\native\run.py --acad-root $acad --template $blank --out-parent 'D:\Tests' --proxy 'D:\Tests\sample-native.dwg' --plain 'D:\Tests\sample-converted.dwg'
~~~

- 两种样本均可省略，也可多次传入。仅使用可信、本地、已保存的毫米模型空间测试文件。请勿提供正在编辑、附带敏感数据或需要加载第三方外参的图纸。
- 带 `--proxy` 的文件需为 AC1032，且在当前普通 CAD 宿主中确实含可见的模型空间代理。原专业解释器已加载时，真实原生类不能替代这个测试条件。带 `--plain` 的样本应当可以完全投影，且不包含受保护的特殊对象。
- 若省略代理样本，程序只验证类型标识、普通嵌套块、过深嵌套和所提供的普通对照。不要把这种运行记为真实天正验证。
- 每次执行都会生成独立子目录和 `summary.json`。测试复制到该目录的图纸、日志及可选 `--keep-views` 导出的快照可能含项目数据，仅限本地核对。请勿将测试目录一并提交到公共仓库。
- 加 `--reopen` 时将嵌套测试图另存到本次独立目录的 `nested` 下，重新核对每个代理的句柄和外层块的只读状态。这些图已被调整块结构，不能用于交付。

## 验证范围

1. 读代理的原始类型和句柄。区分天正普通洞口与组合洞口。代理缺少专业信息时保留只读状态，不依靠图层名或矩形轮廓推测门窗尺寸。
2. 使用 AutoCAD 的块记录对象重新分配所属关系，仅在测试数据库中把真实代理置于两层普通块内。核对实际代理数量，避免通过跨库插入时漏掉代理形成误测。比较操作前后的完整投影和历史形状，检查预检与执行均拦截移动、复制、换层、插入已有定义等操作。普通嵌套块仍能按原规则修改。
3. 真实代理整图走 `TrialDrawing.Render`。即使清单只增加普通线段，也必须拒绝跨宿主另存试改。原件、样本和起始模板的文件摘要必须不变。

`guard` 为可选只读原因。`proxy` 和 `native` 表示当前图元本身，`nested-proxy` 和 `nested-native` 表示图块中首个识别出的专业对象。后缀通常为原始 DXF 类型。`TDbGroupOpening` 与 `TDbOpening` 共用 `TCH_OPENING`，组合洞口特记为 `TDBGROUPOPENING`。`unverified` 表示定义无法完整核查。出现 `guard` 时 `locked` 与 `partial` 都为真，`placement` 不可用。该标识只说明保护原因，不能用来量取或推断实际门扇类型。代理即使没有可显示简图也不会被替换成假几何。

此测试不启动天正桌面，不验证专业命令和完整图纸打印。真实工程修改请在匹配的专业宿主中进行，或由专业宿主另行转换兼容副本后核对内容。
