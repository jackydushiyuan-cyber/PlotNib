# 跨图关联与独立工作副本验收

## 项目中的记录

`ProjectStore.ObjectLinks()` 返回当前已提交项目、关联头、未撤销关系和本地操作日志。两图的名称与句柄组成一条关系，在同一图纸对内实行双向一对一约束。相同句柄可以在不同的图纸对中独立使用。

- 确认和撤销均须提供预览时的项目 ID 和关联头 ID。初始本地头为空字符串。两张图的已保存单图版本、项目记录、实际文件和历史数据块需吻合。其他窗口里尚未落盘的变化由宿主命令另行阻止。
- 关系绑定确认时的两个 DWG 摘要。更新图纸后，若内容不同则原关联列为待核。整套回退到相同内容可以重新使用未撤销的原关联。已经明确撤销的关系不会因图纸回退而复活。
- `ObjectLinkView.Current` 仅说明存档依据仍适用于这两个文件。宿主仍须验证具体图元、坐标系和观测。存储模块不解析 DWG，不判断窗是否真的存在，也不执行几何修改。
- `ObjectLinkRecord.Context` 为可选单行文本，最长 2048 个 UTF-16 代码单元。调用者负责按已知格式校验。备注最长 160 个代码单元。关联文件可能包含图纸信息，仅保存在本地项目内。

`.plotnib/project/links/` 保存按顺序编号和 SHA-256 命名的不可变文件。关系头为同级 `links.head`。写入方持有项目目录共享写锁，先写临时记录、复核图纸和头，再替换头指针，最后规范化记录文件名。头切换前遗留的临时记录不会生效。头切换后尚未改名的记录须与头摘要和整条前序链一致，经核验可读，下一次发布时补齐命名。丢失头、尾记录或中间记录均会阻止读写。完整性检查不能替代独立备份，无法检测整个记录目录与头同时被抹除或成套恢复为旧副本。

## 副本继承的边界

`Checkout` 在主项目写锁内读取来源资料，在尚未发布的独立副本目录形成 `.plotnib/project/links.seed`。该文件摘要写入副本第一个项目节点的可选字段 `InheritedLinksId`，以后各节点沿用。新版本先检验来源再发布副本目录。只读整套导出仍仅含图纸。

| 场景 | 预期行为 |
|---|---|
| 从最新节点建立副本 | 固定当时关联头和仍适用于两份原文件的原始确认记录。过期记录只报告跳过数 |
| 同一整套节点上，先后建立两个副本，中间新增确认 | 两个副本可以有相同的图纸起点和不同的关联快照 |
| 从历史节点建立副本 | 固定跳过原因，不猜测该节点当时的关联头 |
| 既有旧版副本 | 保持兼容，显示未保留来源，不从当前主稿自动补写 |
| 副本内撤销继承 | 在本地追加“撤销继承”，指向主项目的原确认 ID。后续重新确认产生新的本地事件 |
| 主稿后来修改或撤销 | 已建立副本保持创建时的依据。接收图纸变更不会带回副本关系记录 |
| 继承包缺失、被替换、内容损坏 | 核查关联、校验项目及核对主副本共同来源时报告错误。不要手改摘要 |

`Active` 同时含本地和继承记录，`Stale` 与 `Inherited` 分别统计其中的待核和继承项，两者可能重叠。`Log` 和 `Events` 只统计本地提交。继承记录保留原 ID、时间、项目与来源头，不产生新的确认。副本首次确认前可以已有继承关系且本地头仍为空。64 位 Windows 本机文件系统上的单个继承包上限为 32 MiB，不能作为跨联网存储或真断电一致性的保证。

## 集成注意事项

`ObjectLinks()`、`VerifyObjectLinks()`、确认与撤销方法自行获得同一目录的写锁，禁止在调用者已经获得该锁时再次调用。`VerifyObjectLinks(all, report.Issues.Count==0, cancel)` 仅供完整项目校验末尾复用已经通过核验的历史数据块。当前 DWG 可能在两次核验之间被其他程序改动，因此每张有关联的图纸仍要在锁内重新计算一次文件摘要。独立校验应调用无参方法。项目历史和链接历史的完整性保护不含身份认证或不可抵赖签名。

单图保存、整套存档、恢复和只读导出均独立于关联记录。遇到损坏的继承包，仍可以保全 DWG，项目审核会继续报告错误。此时不得用该继承包确认或撤销关联，也无法通过主副本来源核查。最新主稿关联链损坏时，创建可编辑副本会中止。临时副本保留供检查，不进入工作副本列表。

## 复核

测试程序仅在输出目录下创建独立样本，使用带 DWG 文件头的随机字节验证存储流程。它们不加载 AutoCAD，不对真实对象的类型或打印效果作结论。以下命令从插件源码目录执行。若在安装包中没有测试文件，请使用源码。

```powershell
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$files = foreach ($name in 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees','ObjectLinks','InheritedLinks') {
    Join-Path 'src' "$name.cs"
}
$out = Join-Path (Split-Path -Parent (Get-Location).Path) 'work\agent-links'
[void][IO.Directory]::CreateDirectory($out)
foreach ($test in 'tests\ObjectLinksTests.cs','tests\links\InheritanceTrial.cs','tests\links\LinkProcessTests.cs','tests\links\SnapshotRaceTests.cs') {
    $sources = $files
    if ($test -like '*SnapshotRaceTests.cs') {
        $sources += 'src\WindowMatching.cs','src\WindowReviewModel.cs','src\WindowReviewSession.cs'
    }
    $exe = Join-Path $out ([IO.Path]::GetFileNameWithoutExtension($test)+'.exe')
    & $compiler /nologo /codepage:65001 /utf8output /optimize+ /platform:x64 /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll /target:exe "/out:$exe" @sources $test
    if ($LASTEXITCODE -ne 0) { throw '编译失败' }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw '验收失败' }
}
```

- `ObjectLinksTests.cs` 覆盖双端冲突、过期提交、并发写入、历史损坏和两次真实子进程中止。
- `InheritanceTrial.cs` 验证副本建立、独立改图、回退、父项目变化、继承清单丢失和旧版兼容。
- `LinkProcessTests.cs` 启动两个独立进程，等两者读到相同项目与关联头后同时放行，覆盖十组确认、撤销、整套提交、单图保存、回退及复制竞争。另在回退的五个阶段中止子进程，核对未决时阻止操作，恢复后继承与本地记录依旧独立。任一进程都可以先完成，测试不假定固定次序。
- `SnapshotRaceTests.cs` 在读取窗口观测期间保存单图或暂停记录，在单图审查和关联复核之间直接替换文件，在暂存撤销时损坏前序记录或继承包。另核对损坏时的存档、复制和导出边界。

实图联调还应在两个宿主窗口同时打开同一项目的不同图，分别验证未保存编辑阻止确认、锁竞争提示、取消后无新记录，以及 DWG 内容在关联操作前后保持一致。
