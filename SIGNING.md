# Code signing policy

PlotNib 0.14.0 和 0.15.0 均为公开预览版。这两个版本的三个自有 Windows 程序均未签名。当前未获 SignPath Foundation 批准或背书。发布页应标明实际签名状态、签名者和对应版本。SHA-256 用于核对字节，不能单独证明发布者身份。

## 维护者与审批

[仓库维护者](https://github.com/jackydushiyuan-cyber)负责本仓库的提交、外部贡献复核和发布审批。外部贡献必须经过维护者审核，尤其是工作流、构建脚本、安装程序及依赖变更。申请生产签名前需核实所有有权操作成员的双因素认证、权限和审批人名单。每次生产签名均需人工核准。不得把生产签名权限交给公共 PR、机器人或 AI。

## 签名范围

只为从本项目已审核源码构建的 `PlotNib.dll`、`PlotNib.exe` 和 `PlotNibAssistant.exe` 申请签名。要求三者的 ProductName 为 PlotNib，ProductVersion 和 FileVersion 与构建版本一致。插件 DLL 只签一次，由两个安装包共用。上游 Python 运行时、Autodesk 和天正组件、第三方库、动态生成的 CAD 辅助模块和用户图纸均不在本次签名范围。安装脚本及 ZIP 用发布摘要核对，不能宣称整个包的所有文件都经过 Authenticode 签名。

正式候选须经 Windows 信任链、时间戳、批准的签名证书 SHA-256 指纹及程序内容比对，再用最终压缩包完成[本机验收](QUALIFICATION.md)。签名返回前后版本或代码发生变化必须重新开始。遇到异常立即停止发布，按[安全说明](SECURITY.md)私下报告。用户不要关闭 CAD 安全检查，也不要导入来历不明的根证书。

## Privacy policy

图纸、历史、工作副本及会审记录默认保留在本机。外部助手、模型接口和联网检索仅在选择使用时接收相应的请求数据。发送前请检查选区、项目摘要、提供商和账户设置。具体条款按所用服务核对，例如 [OpenAI](https://openai.com/policies/privacy-policy/)、[Google](https://policies.google.com/privacy)、[Crossref](https://www.crossref.org/privacy/) 和 [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)。自行配置的其他服务遵循其各自政策。

本机验收工具不上传任何数据。Windows 在验证证书时可能执行系统配置的证书状态检查。请勿公开本地日志、临时 DWG、私有路径、证书私钥或访问凭据。签名请求只包含三个自有二进制文件，供受控构建与签名流程使用。

参考 [SignPath Foundation 规则](https://signpath.org/terms) 和 [Autodesk 程序签名说明](https://help.autodesk.com/view/OARX/2024/CHS/?guid=GUID-0A93626D-8389-45FC-969B-B86A2F37D691)。
