# 本机发布验收

在可信源码目录中运行。需要 Windows x64、PowerShell 7、Python 3.11 以上、Node.js 20 以上、Windows SDK x64 SignTool、AutoCAD 2024 和原厂空白毫米样板。按本机位置调整路径。完整回归需要本地 NTFS 临时目录。不要在工作电脑上直接运行来自陌生 PR 的代码。

~~~powershell
$inputs = @(
  '--acad-root', 'C:\Program Files\Autodesk\AutoCAD 2024',
  '--template', "$env:LOCALAPPDATA\Autodesk\AutoCAD 2024\R24.3\chs\Template\acadiso.dwt",
  '--python-embed', 'D:\Downloads\python-3.14.11-embed-amd64.zip',
  '--previous', 'D:\Downloads\PlotNib-0.14.0-AutoCAD2024-x64.zip'
)
python -I -B -X utf8 tools/qualify.py @inputs
~~~

`--previous` 可省略，省略后不含真实旧版的升级还原测试。旧包只接受 v0.14.0 公开的 AutoCAD ZIP 且必须通过预置摘要核查。脚本不运行旧版安装程序。Windows SDK 安装位置特殊时传 `--signtool` 指定完整路径。每轮新建 `build/qual-随机值`。失败时查看 `private` 对应日志，在源码、构建和回归记录未变时可用 `--reuse-build` 重试。

## 如何判断结果

- `report.json` 的 `status` 表示本次自动测试的结果。`channel` 区分未签名预览与已签名候选。全部通过后才生成 `packages` 及最终 SHA-256。不要把本地报告当成独立机构的认证。
- CAD 插件从刚生成的包中提取。每个宿主会话都通过 `PLOTNIBBUILD` 核对实际加载的程序集。另测 AC1027 和 AC1032 图块替换，以及合成的专业对象保护。后两项使用独立辅助模块。
- 安装测试只把安装脚本的用户目录查询定向到临时目录，比较真实安装文件、移出和移回插件、升级和恢复后的内容。不会更换用户插件。`private/scratch.log` 记录独立临时目录。保留现场用于诊断，复核后可自行归档或清理。
- `desktop`、`tianzheng` 和 `third_party_machine` 独立记录，后台通过不会将这些项目改成通过。正式发布须补齐适用项目的人工结果。
- 只供内部验收。不会自动发布或上传，不将安装包、报告、样图或本机测试日志写入 Git。

## 签名返回

未签名测试通过后生成 `to-sign.zip`。审批者须独立核对来源、提交、构建记录和请求摘要。只从已授权且可验证构建来源的签名渠道接收同一批文件。解压到仅含三个二进制文件的新目录。保留原源码、构建目录和基准报告。签名者证书的 SHA-256 应由已确认的发布者渠道提供。

~~~powershell
python -I -B -X utf8 tools/qualify.py @inputs --baseline build/qual-原轮次 --request-sha256 $approvedRequest --signed-dir D:\Signed --signer-sha256 $approvedSigner
~~~

工具拒绝缺件、多件、代码内容变化、证书不匹配、时间戳缺失或不可信签名。重算两个包的 `bundle.sha256` 并再次在真实控制台验证。`tests/signing_probe.ps1` 只对无业务功能的测试程序集使用一次性证书，私钥留在进程内，不安装根证书。详见 [Code signing policy](SIGNING.md)。

## 桌面、天正及异机复验

用独立测试配置，先确认没有加载其他版本。核对 `PLOTNIBBUILD` 显示 desktop、版本与报告 DLL 摘要。打开独立的空白毫米样图，按 README 验证保存、版本对比、局部接收、撤销和重新打开。确认取消对话框后焦点正常，切换视图、关闭和退出没有异常。遇到授权或恢复提示由操作者处理。

天正建筑需另启对应专业，确认墙、门窗和柱为原生实体，修改后重开并对比打印和兼容副本。用另一台机器再测首次安装、升级和移除。记录系统、宿主版本、包摘要、检查项目、实际观察、结果和复核人。保留失败证据，不上传用户图纸。
