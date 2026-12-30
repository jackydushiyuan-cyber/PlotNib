# 五图 A3 试印

用 Windows 版 AutoCAD 2024 Core Console 对刚由 `DWGOFFICE` 生成的本地测试项目进行试印。需要本机已有 `DWG To PDF.pc3`、`monochrome.ctb`，以及 Python 3.10+、`pdfplumber` 0.11 和 Pillow。优先调用 Poppler 的 `pdftoppm`，找不到它时使用 pdfplumber 自带的渲染接口。

在仓库根目录打开 PowerShell，按实际位置替换路径。新建的结果目录位于 `--out-parent` 之下，父目录必须存在，并且位于输入项目之外。

```powershell
$acad = 'C:\Program Files\Autodesk\AutoCAD 2024'
$project = 'D:\Temp\Office-example'
python -I -B -X utf8 tests\plot\office_plot.py --acad-root $acad --project $project --out-parent $env:TEMP
```

仅使用自己刚生成且可信的测试图。脚本要求项目只有 `p0001` 一个整套节点，并检查五份 DWG 与该节点的长度和 SHA-256。摘要只能发现内容变化，不能证明来源可信。没有联网、安装插件或修改绘图配置的步骤。Core Console 只打开新目录中的副本，运行 `-PLOT` 后不保存页面设置或 DWG。脚本结束时再次核对输入图、版本记录、参数、报告和图纸副本。

## 阅读结果

- `pdf/` 存放五份独立的 AutoCAD 原生 PDF。每份为一张 A3 横向图，按模型空间范围等比居中，以较紧的一边预留约 7 mm。**自动布满纸面仅供校图，不是固定比例出图。**
- `preview/` 存放逐页渲染的 120 dpi 预览。请逐张检查图名和最外侧尺寸是否完整，再放大 PDF 查看门窗、踏步、文字位置与线宽。
- `plot-result.json` 记录版本和各图摘要、矢量路径数、线宽分布、纸张与模型尺寸、估算比例分母、墨迹距左上右下的毫米数，以及宿主临时文件清理警告。
- 自动核查要求每张图均为单页、黑白、无位图，有至少三档矢量线宽，并根据模型范围验算墨迹边界。若当前绘图仪输出 SHX 文字批注，脚本将它们按文字和出现次数与同一张图的模型空间 `TEXT` 比较。`matched_shx_notes` 为空时未做批注比对，脚本不会为此改变用户设置。

以上检查只适用于此五图样例。它们不能证明图内没有错位、文字重叠或专业设计问题。宿主日志及 SHX 批注可能包含本机路径或图中文字，公开分享前请先核对。
