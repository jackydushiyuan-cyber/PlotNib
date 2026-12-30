# 离线验证跨图窗对话框

在 Windows 上使用 64 位 .NET Framework 4.x 和 WinForms。在插件源码根目录运行以下命令。

~~~powershell
.\tests\forms\run.ps1
~~~

如需观察默认尺寸和允许的最小尺寸，运行以下命令。程序会把 4 张合成控件位图放入新建的临时目录并打印位置。

~~~powershell
.\tests\forms\run.ps1 -Render
~~~

程序在独立 STA 进程中调用生产代码 WindowUI.Setup、WindowUI.Choose 和 WindowReviewModel.Suggest，复用 DialogLayout.cs 中的真实字号、配色、边距与按钮布局。仅在测试程序里替代宿主的 ShowModalDialog。测试保持窗体不可见，设置合成控件值，等待真实计时器刷新，然后根据按钮的可用状态和 DialogResult 模拟确认或取消。不会启动 AutoCAD、读取用户图纸、向桌面发送输入或截图。

检查范围包括长文件名及图元名、并行基准、精确原点、输入变化后的确认状态、已知和未知分格、单侧未配对、手动选择和恢复建议。每种尺寸检查控件边界、同级重叠、按钮容纳文字以及列表至少能显示一整行。失败时脚本报告非零退出状态。

DrawToBitmap 在某些环境下不绘制不可见 DropDownList 的选中内容，程序会另外检查真实控件文字与提交的句柄。位图适合检查布局，不能证明宿主的焦点、快捷键、下拉菜单、屏幕缩放和多显示器行为。测试替身只应随源码测试分发，不能并入插件 DLL。
