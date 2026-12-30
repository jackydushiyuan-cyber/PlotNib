# 只读窗关联测试

在项目根目录使用 PowerShell。离线计算依赖 Windows 的 .NET Framework 4.x x64 编译器。测试不写入主图，也不需要安装 PlotNib。

```powershell
.\tests\matching\run.ps1
.\tests\matching\run.ps1 -Stress
```

默认验证投影、反向视图、分格变化、无效输入、重叠歧义、1000 组随机对照、2 万扇密排和已有 76 组观测。加 `-Stress` 将密排和同位重复测试扩大到 20 万。计时只覆盖候选计算。

## 本机从空白图生成六份 DWG

需要已安装的 AutoCAD 2024、可信的原厂毫米级空白 `acadiso.dwt` 和 Python 3.10 以上。用实际路径替换下面两个变量的值，无第三方 Python 依赖。

`-MakeFixtures` 会先检查 Core Console 日志判定逻辑，再启动宿主。单独运行 `python -I -B -X utf8 .\tests\matching\test_fixture_console.py` 可离线复测。绘制与重开都要求退出码为零、成功标记单独出现一次、全程没有 Lisp 或控制台错误。重开时逐个核实五条线，最后一次 `entnext` 可以返回空值或 `ENDBLK`，额外图元会导致验证失败。

```powershell
$acad = Read-Host 'AutoCAD 2024 安装目录'
$template = Read-Host '原厂 acadiso.dwt 完整路径'
.\tests\matching\run.ps1 -MakeFixtures -AcadRoot $acad -Template $template -Python python
```

只生成图纸时可运行 `python -I -B -X utf8 tests/matching/make_fixtures.py --acad-root $acad --template $template`。可选 `--out-parent` 或测试入口的 `-OutParent` 指定已有本地目录。默认使用临时目录。每次新建独立子目录，完成全部重开、几何和模板校验后才发布 `fixtures.json`，并发运行时按本进程输出的清单路径读取结果。生成的图纸、模板、日志和临时文件仅留在本机，源代码包不包含这些内容。

| 目录 | plan.dwg | front.dwg | 预期 |
| --- | --- | --- | --- |
| base | C1 四线，两个窗宽均 1500 | C1_E 矩形，宽 1500，高 1800 | 两个精确候选 |
| duplicate | 首窗同位复制，次窗保留 | 与 base 相同 | 首窗关系有歧义，次窗精确 |
| conflict | 首窗宽 1800 | 首窗宽 1700 | 首窗差异候选，次窗精确。若已确认共同起点为 1500，可做双方改宽冲突测试 |

模型空间仅有静态块参照，每个定义由 5 条直线组成。两个窗的项目左边坐标分别为 1500、4500 mm。平面轴为 `0,0,0`，立面轴为 `10000,900,0`。若要验证已确认关系的后续变化，先复制 base 到独立测试项目并建立关联，再用对应变体作为后续版本。不同 DWG 上可能出现相同句柄。应将项目、图纸、版本和句柄一起使用。

```powershell
$file = Read-Host '本次生成的 fixtures.json 路径'
$book = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
$book.samples.'base/plan'.firstHandle
$book.samples.'base/front'.firstHandle
$book.samples.'duplicate/plan'.firstCandidates
```

## 范围与限制

输入必须由上层核实楼层、同一轴段、视图方向及毫米单位。`WindowSpan.Project` 把原点和有向轴转换成统一的沿轴坐标，上层负责排除其他墙排或楼层。分格按输入起点至终点的顺序给出比例。投影反向时自动反算，镜像块需另行确认。空数组表示已确认无分格，null 表示证据缺失。

默认双端容差为 0.01 mm，分格比例容差为 0.00001。双向唯一且分格一致返回 exact。同位重复保留 ambiguous。不完整、不可见、镜像或单位异常的观测返回 unsupported。已定位的此类观测也会阻止其他窗误配。两端变化各在 300 mm 内且区间重叠的唯一候选可进入 review。近似匹配不能占用已有精确或歧义位置。缺少可用对侧时返回 unmatched 或 blocked。所有候选都需人工确认，不能据此改图或自动继承身份。

观测回放读取 `examples/window-review/observations.json`，遮掉名称和身份后用已知对应关系核对结果。现有 76 组包含 132 个有基线身份且可测的平面实例，76 个精确、54 个差异、2 个超出范围。另有 16 个未支持、4 个原位重建后的几何相似样本。原位重建仅靠几何不能判定身份。这些组合复用同一批样图，不能推算独立工程的正确率。
