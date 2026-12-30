# 在新工作副本试改多张图

## 需要的数据

- 确认主稿项目、整套提交编号和允许改动的图纸。可先在主稿运行 `DWGWTSCAN` 识别不支持的图纸，再用 `DWGWTBASE` 导出基线。基线只给出图纸名称、摘要、项目编号与项目 ID。
- 0.5.1 的整图限制代码来自新版 `DWGSETVIEW`。单图 `DWGCONTEXT`、`DWGTASK`、试改基线和旧会审页均不提供这项判定。通过它们定位对象时，请额外用 `DWGWTSCAN` 核实。不要把没有限制代码解读为可以直接写入。
- `plotnib/trial-base/1` 的 `project` 是整套提交的 ID，`code` 是便于显示的编号，`drawings` 每条有 `sheet`、`base`。一个基线最多列出 500 张图。不要把相同的编号当作不同目录中同一份提交。
- 要改现有实体时需有实际 `DWGTASK` 选区或 `DWGCONTEXT` 快照。核实图名、底图摘要、毫米单位、坐标方向、可改对象及保留项。原文复制 `sheet`、`project` 和对应 `base`，不要补写路径。两张图可能内容相同，仍要按图名区分。
- 将每张图的意图做成一份[单图清单](plan.md)。在同一图内复制先于修改，原对象至多修改一次。不要用重复创建的几何模拟删除、隐藏原图或伪造图元来源。

## 提交给协作页或 CAD

输出严格 UTF-8 JSON。总计 1 至 32 张图，每张只出现一次，合计不超过 500 项操作，整个文件不超过 1 MiB。主标题最多 140 个 UTF-16 单元。清单中不带路径、授权标记、CAD 命令或脚本。下面的值仅示意字段，禁止用于真实落图。

```json
{
  "format": "plotnib/trial/1",
  "project": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
  "title": "调整平立面标记",
  "drawings": [
    {
      "sheet": "plan.dwg",
      "plan": {
        "format": "plotnib/1",
        "base": "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
        "title": "标记上移",
        "operations": [{"op": "move", "handle": "1A", "by": [0, 100]}]
      }
    },
    {
      "sheet": "front.dwg",
      "plan": {
        "format": "plotnib/1",
        "base": "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
        "title": "标记右移",
        "operations": [{"op": "move", "handle": "24", "by": [100, 0]}]
      }
    }
  ]
}
```

协作页的“多图试改”可导入基线和单图方案，或直接核验整批清单。外部工具可在解压目录执行下列命令。参数和文件名按实际情况替换。标准输出是 JSON，工具不操作 CAD。

```powershell
python -I -B -X utf8 tools/trial/trial.py inspect --base base.json
python -I -B -X utf8 tools/trial/trial.py make --base base.json --title "调整标记" --drawing plan.dwg plan.json --drawing front.dwg front.json
```

## 在试改中调用已有图块

- 从当前 DWG 的任务或用户确认的图块列表取得确切名称。先核对块的用途和基点，保持原定义。`insert` 需要图内已有的非空普通二维静态定义，单位为毫米或未指定。仅支持 0.0001 到 10000 的正等比缩放，角度在 -360 到 360 度之间。
- 对已有的普通正等比块参照可用 `move`、`copy`、`setLayer`。目标和成员图层需可访问。要复制相同家具并移动原件时先复制再移动。优先使用主稿已存在的适合图层，以便后续按图元接收。
- 带属性、动态、匿名、嵌套、含外参或专业代理的块不使用这个流程。不在网页猜测未知的图块结构。CAD 会按实际块定义、成员、基点和变换复核，重开复核失败则不发布。

## 落图与接收

1. `DWGWTAPPLY` 在主稿中核对本地 JSON、整套节点和各图已保存版本。用户指定独立目录名，核对后创建新副本。输入文件应在历史目录之外。批量试改不接受 `NEW`。使用普通毫米制、二维模型空间、AC1032 格式的 DWG，单图最多 128 MiB。专业对象、代理、布局内容、动态块、外参等可能整图拒绝。兼容性通过后仍需核对每一项操作。
2. 全部图纸验证成功才会发布副本。副本 `p0001` 保留共同起点，`p0002` 记录本次试改。每张发生修改的图均有“AI 协作”记录和实际变化。失败时保留诊断结果，勿移动临时目录冒充成果。
3. 说明改了哪些图、哪些对象，哪些没有修改，主稿是否仍在原提交。主稿用 `DWGWTSTATUS`、`DWGWTDIFF` 查验。只在用户确认后逐图 `DWGWTMERGE`，复查工作区再保存并提交整套。过期基线应从当前图重新取证。未选图、争议图元与未审核的主稿改动均应保留。
