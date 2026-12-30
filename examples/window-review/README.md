# 两扇窗的跨图核对实验

AutoCAD 2024 后台保存、重新打开并导出 DXF 后，从普通静态窗块、墙线与线性尺寸提取 23 组观测。平面图与立面图的起点对应关系由实验预设，立面原点比平面向右偏 10000 mm。A、B 是两条用于推演的剖切位置，无独立剖面图。样图只验证局部关系，不能用作工程成图。

在此目录用 Python 3.10 以上版本运行，无需安装依赖。脚本仅查询 observations.json，直接修改 DWG 不会更新观测。

```powershell
python -I -B -X utf8 review.py --plan move
python -I -B -X utf8 review.py --plan move_fixed --front front_move
python -I -B -X utf8 review.py --plan wide_fixed --front front_alt
python -I -B -X utf8 test_review.py
```

| 平面样本 | 实际操作 |
|---|---|
| plan、move、move_fixed | 起点、窗右移 300、右移并更新左右墙边和尺寸界线 |
| wide、wide_fixed | 横向放大到 1800、同时更新墙洞和尺寸 |
| copy、mirror、replace | 复制、镜像保留原件、镜像删除原件 |
| erase、explode | 删除、分解 |
| rebuild、sameplace | 复制后删原件、副本移回原位且删除原件 |
| dim_text、drag | 尺寸文字覆写为 1800、只拖动文字 |
| definition | C1 中挺由距左 750 移到 600，两扇窗共用定义 |
| other、split | 只移 W18、同时移两窗且改宽 W17 |
| return、rollback | 移走再移回、历史模块实际恢复起点 |

立面样本 front、front_move、front_wide、front_alt 依次对应起点、右移 300、宽 1800、宽 1700。复核包的 dwg 目录按上述名称存放独立样图。reports.json 含 19 × 4 种组合的输出。独立样图里的坐标、编号与哈希仅适用于该实验，不能用于识别外部文件。

输出中的 changes 为两图观测与共同起点的比较。issues 为关联不符或项目约定待核，conflicts 为同一属性在两图分别被改到不同值，cuts 为穿窗关系发生变化的候选。openingMatches 为假时，墙洞尚未同步，不能确定实际剖切结果。candidates 只列新增表达，不自动创建或删除设计对象。toReview 仅指实验规则中是否存在待核项。

原型限于可信样本、同一楼层、平行坐标系、已确认关联及无旋转的矩形静态块。项目约定的 C1 宽度为 1500 mm。比对长度容差 0.01 mm。此程序不加载外部 DWG，不签发审核结论，不执行合入操作。
