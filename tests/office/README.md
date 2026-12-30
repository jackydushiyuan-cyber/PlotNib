# 五图办公楼集成样本

从本机的原厂空白公制样板生成五张独立、可编辑的 DWG。样本专供图纸关联、局部修改、项目提交和回退测试。图中没有个人图签或课程资料。建筑构造经过简化，不可用于施工或判断规范符合性。

## 插件内直接生成

正式插件中的 `OfficeDraft.Create` 使用构建时嵌入 DLL 的固定图形。用户安装后无需 Python、模板文件或外部绘图脚本。运行时只接收新建的空目录及下表三项参数，分图在独立数据库中建立原生 CAD 实体。关闭后逐张读回，核对模型、图块和六对窗，通过后才以固定名称放进该目录。接口不会把图元写到当前打开的图纸中。生成中断时请保留现场，重试时另选空目录。

开发时从插件根目录执行 `python -I -B -X utf8 tests/office/pack.py --out build/office.bin` 可单独构建资源。编译器参数为 `/resource:build/office.bin,PlotNib.OfficeData`。资源按图和图元去重，保留几何预览、标签、样式和参数组合索引，另存带界点和方向的尺寸记录。写 DWG 时由 OfficeSymbols 识别同型构件并复用块定义，尺寸预览线由原生 RotatedDimension 替代。解码器只从自己的程序集读取该资源，不提供外部文件或 CAD 指令的执行入口。

## 独立回归

在插件源码根目录运行。只检查几何时需要 Python 3.10 或更高版本，全部使用标准库。

```powershell
python -I -B -X utf8 tests/office/test_office.py -v
python -I -B -X utf8 tests/office/geometry_audit.py
```

开发者的宿主测试需要 Windows x64 版 AutoCAD 2024。下面两个路径按本机实际安装及语言目录替换。测试在独立目录里将原厂空白公制样板复制为宿主入口图，编译的测试 DLL 仅由该进程加载。

```powershell
$acad = Join-Path $env:ProgramFiles 'Autodesk\AutoCAD 2024'
$blank = Join-Path $env:LOCALAPPDATA 'Autodesk\AutoCAD 2024\R24.3\chs\Template\acadiso.dwt'
python -I -B -X utf8 tests/office/packed_host.py --acad-root $acad --template $blank --out-parent $env:TEMP --reopen
```

在新建的 `ofd_<随机字符>` 中检查默认组和变体组的数据库、文字居中、视图范围、文件摘要和可编辑图元。结果见 `default.json` 和 `variant.json`。加 `--reopen` 会另起十个不加载测试 DLL 的进程，逐张比较原始几何。可选的 `--sweep` 会额外生成 210 套、共 1,050 张 DWG，逐张读回并复查摘要。开启前请留够本地空间。

`geometry_audit.py` 单独运行时按本样本的 ASCII 字符和 `txt.shx` 字宽估算文字范围。`--sweep` 会自动改用 AutoCAD 重开实测的 30,660 个文字外包框，保存 `bounds.tsv` 和 `geometry.json`。可用 `geometry_audit.py --bounds <本次目录>/bounds.tsv` 重查同一版本的样本。若定位、内容或实体顺序已变，请重跑宿主测试。报告中的碰撞指图纸几何，文字外包框可能包含字形留白。

检查覆盖门扇扫掠、墙与窗洞、房间位置、平面和详图楼梯、剖向及前后梯段遮挡、雨水管位置和分缝移动前后的端点。该样本未独立建模结构柱，检查范围不含结构安全或法规合规性。

### 用原厂模板单独生成参考图

以下备选入口用固定的 AutoLISP 测试脚本在原厂样板副本中生成参考几何，供对比普通 AutoCAD 与插件的输出。此入口独立运行，不随插件安装。

```powershell
python -I -B -X utf8 tests/office/make_office.py --acad-root $acad --template $blank --out-parent $env:TEMP
```

每次都创建全新的 `office-<随机字符>` 目录。指定的父目录须已存在。生成器只在样板副本中创建实体，无需安装 PlotNib 插件或更改宿主安全设置。每张图都在第二个 Core Console 进程中重开，核对模型图元总数、句柄、图层、窗块定义、插入位置、几何和文字，再核对只读重开前后的 DWG 摘要。五张都成功后才写出 `manifest.json`。如未完成，检查每张图在 `scratch` 下的生成和重开日志。

| 参数 | 默认值 | 支持值，单位 mm |
| --- | --- | --- |
| `--window-width` | 1800 | 1500 至 2100，步长 100 |
| `--floor-height` | 3600 | 3360、3600、3840 |
| `--setback` | 1500 | 900 至 1800，步长 100 |

总共 210 组参数组合。离线测试检查全部组合，真实 DWG 生成命令每次只运行指定的一组。参数化示例使用 `--window-width 2100 --floor-height 3360 --setback 900`。不同运行应按几何和角色比较，不能期望二进制文件或句柄相同。

## 五张图及关联

所有尺寸均按毫米绘入模型空间，立面与剖面标高以米显示。数字尺寸线由普通直线和文字组成，编辑后不会自动更新。标签使用基础拉丁字符，以减少对本地字体的依赖。

| 文件 | 核对对象 | 可移动的独立 LINE |
| --- | --- | --- |
| `dwg/plan.dwg` | 首层六跨、入口退台、两部楼梯、南北各六扇窗 | 门厅服务台分隔线 |
| `dwg/section.dwg` | A-A 朝东，剖过西侧第一扇南窗、办公室门、走廊和楼梯 | 一层走廊吊顶线 |
| `dwg/front.dwg` | 南立面五层共 30 扇窗，首层与平面核对 | 雨棚封边分缝 |
| `dwg/stair.dwg` | 西楼梯首层、标准层、顶层，梯段与休息平台 | 顶层上人孔盖板分缝 |
| `dwg/roof.dwg` | 屋顶上人孔、双向找坡与南北各四处排水口 | 上人孔盖板分缝 |

剖面省略可移动桌椅。平面图库符号仅提供俯视几何，无法直接推断桌面厚度、桌腿或抽屉位置。走廊吊顶线连接两侧门洞上方的墙面，初始净宽 2160 mm，净高 2700 mm。首层示例上下移动 100 mm 后仍高于门顶、低于梁底。

楼梯与屋面画的是同一处上人孔。项目冲突测试把楼梯分缝沿清单位移正向移动，屋面分缝沿清单位移反向移动，实际均向下 60 mm。正常联动编辑时应给两张图施加同一个实际位移。

在独立工作目录中复制 `dwg` 下的五张图，再纳入项目。在平面图中选择 `front.dwg` 作为立面。默认平面基准为 `0,0,0|0,1500,0`，立面基准为 `0,900,0`。两条平面基准共用第一个零点。预期有四扇外墙窗和两扇退台窗，共六对几何吻合的候选。单独输入外墙基准只覆盖四扇。北立面窗、上层窗和其他三张图的线条不参与这个范围的配对。

平面 `C1` 为四条平行线和单中挺，立面 `C1_E` 为双框、横档和两边线组成的中挺。两图中挺中心均位于洞宽的一半。工作副本中应由用户确认具体配对。不要把不同文件中碰巧相同的句柄作为关系依据。

## 读取本次清单

```powershell
$manifest = Read-Host '生成器最后一行打印的 manifest.json 路径'
$fixture = Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
$fixture.axes
$fixture.pairs
$fixture.sheets.plan.firstHandle
$fixture.sheets.front.firstHandle
$fixture.sheets.section.edit
```

- `parameters` 列出层高、窗洞、梯段、轴网、上人孔和排水参数。
- `sheets.<图名>` 包含相对路径、SHA-256、各类实体数量、使用图层、已重开标志及该图参数。窗图有 `windows` 和 `firstHandle`，每个窗条目具有插入点横坐标 `left`、纵坐标 `base`、宽度及分格。
- `sheets.<图名>.edit` 的 `handle`、`layer`、`start`、`end` 指向可单独选择的直线，`delta` 给出建议平移向量。测试局部移动时先核对工作副本的初始摘要和直线端点。
- `pairs` 为按南立面从左到右排列的六个预期窗对。

请仅将源码加入发布包。DWG、样板、控制台日志和试验项目都留在本机，宿主可能在文件属性或日志里记录机器信息。
