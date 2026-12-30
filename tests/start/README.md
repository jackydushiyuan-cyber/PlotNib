# DWGOFFICE 宿主回归

在已授权的 Windows 版 AutoCAD 2024 上测试。先运行仓库的 `build.ps1`。需要本机 Python 3.10 或更高版本，无需安装 Python 第三方包或插件。

在仓库根目录打开 PowerShell，按本机安装位置调整路径。模板必须是原厂空白公制 `acadiso.dwt`。输出父目录需事先存在，建议使用较短的本地路径。

```powershell
$acad = 'C:\Program Files\Autodesk\AutoCAD 2024'
$dwt = Join-Path $env:LOCALAPPDATA 'Autodesk\AutoCAD 2024\R24.3\chs\Template\acadiso.dwt'
python -I -B tests\office_start.py --local-build --acad-root $acad --template $dwt --out-parent $env:TEMP
```

可追加 `--brief "D:\Temp\office-brief.json"`，多测一组从五图起步页下载的有效参数。脚本只读取原件，向命令传递测试目录中的副本。

脚本核对构建清单，固定 DLL、网页和包描述文件，在新建的 `dt-start-*` 目录中通过 Core Console 独立运行以下检查。

- 拒绝含额外字段的参数。在最后一步输入 `CANCEL`。两次操作都不得创建项目或改动原有文件。
- 在同一个含空格的父目录下用默认尺寸和另一组尺寸各建一个独立项目。核对五图文件摘要、首个整套版本 `p0001`、参数及来源条目、初始核查网页和 JSON。
- 默认组重开首层，变参组和可选网页组均重开五图。通过 `DWGCONTEXT` 与独立的几何样本逐项比较，包括窗块内部线条。每组执行 `DWGPVERIFY` 和 `DWGWINREVIEW`，确认首层南向六对窗的句柄、位置和分格与创建时一致，关联登记数仍为零。
- 对初始和重开后的核查页逐字节比对本次构建的模板，仅允许嵌入对应的报告和摘要。

成功时输出测试目录和耗时，目录内的 `test-result.json` 记录 DLL 摘要、各图摘要和已重开图纸的图元数。失败时可查同一目录中的阶段日志。测试只覆盖命令行流程，不覆盖桌面对话框、天正专有对象或工程合规审查。
