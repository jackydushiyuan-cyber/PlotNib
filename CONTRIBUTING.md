# 参与 PlotNib

第一次参与，可以试一次离线示例，把遇到的第一个障碍写进 Issue。文档勘误、匿名样例和小范围修复都欢迎。

## 提交反馈

1. 先搜索相似问题。选择「使用问题」或「功能建议」，写明你正在完成的任务。
2. 用空白图纸、内置五图或自己有权公开的最小示例复现。截图裁去图签、地址栏、路径和账号。敏感问题按[安全报告](SECURITY.md)处理。
3. 如果问题只在 CAD 中出现，请补充 AutoCAD 版本、是否加载天正、文件格式和具体命令。

## 在源码仓库运行检查

在短路径下使用 Windows x64、.NET Framework 4.x 的 x64 编译器、Node.js 20+ 和 Python 3.11+。Python 的 SQLite 需要支持 `serialize` 和 `deserialize`。在仓库根目录运行 PowerShell。

```powershell
node tests/page.cjs
python -I -B -X utf8 tests/live_design.py
./tests/regression.ps1 -Python python
```

前两条可快速验证网页逻辑和设计流程。最后一条运行无需 AutoCAD 的 Windows 回归，在本地 `build/regression.json` 记录进度。临时目录需要支持硬链接。如果 `python` 指向商店占位程序，请将 `-Python` 的值换成实际解释器路径。

真浏览器、AutoCAD 宿主与天正兼容性另行验证。涉及 DWG 读写时，在可信环境用独立样图检查改动范围、主稿完整性和回退结果。详见 [构建](README.md#从源代码构建)和[副本复测](README.md#在空白副本上复测)。

## 提交改动

- 从默认分支新建分支，一次 PR 解决一个问题。说明如何触发、改动效果、已跑的测试和未验证的环境。修复缺陷时尽量附能复现的测试。
- 新增发布文件时核对 `release.py` 的打包列表。涉及旧版命令、历史格式或外部 AI 数据时，说明兼容性和数据范围变化。
- 只提交有权按项目许可提供的内容，并保留第三方来源与许可。提交前用 `git diff --cached --stat` 检查清单，排除私人图纸、图库、商业 SDK、会话记录和本机构建产物。
