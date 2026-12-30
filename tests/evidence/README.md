# 窗几何证据的 AutoCAD 宿主测试

### 独立测试平立面配准

在插件源码根目录执行下列 PowerShell 命令。此项只需要 .NET Framework 4.x 编译器。测试在内存中合成平面和立面，覆盖 -360° 至 360° 的 721 个整数角度、平行退台墙共用立面、起点沿墙错开、同一投影出现多个候选、平立面顺序颠倒、分格未知、镜像、删除、保存基准与重新核查。运行时不读项目或 DWG。

```powershell
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = foreach ($name in 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees',
                             'ObjectLinks','InheritedLinks','WindowMatching','WindowReviewModel','WindowReviewSession') {
    "src\$name.cs"
}
[void][IO.Directory]::CreateDirectory((Join-Path (Get-Location) 'build'))
& $compiler /nologo /codepage:65001 /platform:x64 /target:exe /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll /out:build\RegistrationTests.exe @source tests\evidence\RegistrationTests.cs
if ($LASTEXITCODE -ne 0) { throw 'RegistrationTests compilation failed' }
& .\build\RegistrationTests.exe
```

### 在 AutoCAD 中测试几何读取

日常开发可用 AutoCAD 2024 的空白公制样板完成回归。此项需要 Windows x64、AutoCAD 2024、.NET Framework 4.x 编译器和 Python 3.9 以上版本。Python 端只用标准库。

在插件源码根目录执行下列 PowerShell 命令。如果 AutoCAD 安装位置或样板语言目录不同，按本机实际位置替换。

```powershell
$acad = Join-Path $env:ProgramFiles 'Autodesk\AutoCAD 2024'
$blank = Join-Path $env:LOCALAPPDATA 'Autodesk\AutoCAD 2024\R24.3\chs\Template\acadiso.dwt'
python -I -B -X utf8 tests/evidence/host.py --acad-root $acad --template $blank --work build/evidence
```

脚本在指定的本地目录下新建 `ev_<12位随机字符>`，编译独立测试 DLL，将样板复制成一次性 DWG，再启动 AutoCAD Core Console。测试命令只接受带标记的独立工作目录。几何控制样本在未保存的内存数据库内建立并随事务回滚。脚本检查活动图的 `DBMOD` 及输入和工作副本的 SHA-256，记录 `report.json`、几何观测和控制台日志。测试不会安装插件或更改安全设置。若本机策略阻止加载，请保留 `console.log` 诊断。

### 其他本地样本

| 参数 | 用途 |
| --- | --- |
| `--archive <zip>` | 可替换 `--template`。每份受控 DWG 的摘要必须与 `examples/window-review/observations.json` 一致，逐项核对坐标、宽度和中挺。 |
| `--native <dwg>` | 在普通宿主中读包含代理对象的图。每份至少应有一个代理，所有代理均须保持待核。 |
| `--sample <dwg>` | 只读提取其他可信样本的观测和计数，不能据此推断识别准确率。 |
| `--replay <json>` | 仅用于 T30 V1.0 实验的 snapshot_02、03、22。先核对同名 DWG 摘要，再用留存的墙、窗和门属性验证宿主几何。此项不覆盖天正实时 COM 连接。 |

后三个参数均可重复。只使用本地可信样本。工作目录保留副本、图元号和坐标，请勿将包含真实项目资料的运行目录加入开源发布包。

### 量取范围

- `WindowEvidence.Scan` 处理已声明毫米单位的模型空间。静态块按定义几何及各级插入变换量取。支持由完整直线、无弧无宽多段线组成的矩形框、贯通中挺和四线符号，允许最多八层仅含一个子块的外套块。重复位置保留不同句柄，删除后重建产生新的观测。
- 双框窗按外框计算窗边，双线中挺取中点。自动发现散线立面窗要求两道等距同心闭合矩形，内框、双线横档和中挺同层。上亮分格和开启方式仍需核对。只有矩形外轮廓的块不自动提议。手选可用 `Read` 或 `ReadLines`。旋转后的散线组须传入宽度方向。
- `Usable` 仅表示几何可量取。端点沿底边从定义坐标的小 X 到大 X 变换为世界坐标。原生直墙取较小坐标一侧的墙面。分格比例沿第一个端点指向第二个端点，`Divisions == null` 表示分格未知，空数组表示已核实该几何中没有中挺。只有一根中挺时 `HasRatio` 为真。
- `ViewHint` 仅提示图形所表达的视图。四线开口符号和无中挺的等距四线封口符号提示 `plan`，双框横档窗提示 `front`。通用单框、未核实当前表达方式的天正窗及代理保留 `unknown`。块名和宽高比不能单独判断平面或立面。
- 镜像、剪裁、非正交变换、不可见成员、动态块、外参、混合嵌套、曲线和缺失边界均不直接认定。部分待核对象保留边界供检查重叠。几何相同不代表构件身份相同。
- 天正普通窗只在其原生活动文档中尝试读取专业接口。须同时验证类别、句柄、宽高、窗台、墙厚和唯一的轴向直墙。普通 AutoCAD 代理和无法访问专业接口的离线图都保留待核状态。
