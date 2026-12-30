# plotnib/1 修改清单

根对象只含 format、base、title 和 operations。base 为任务里的 64 位小写 SHA-256，只有已保存的空白毫米模型可以用 NEW。title 写简短可读的变更说明，最长 100 字符。历史面板会记录它。一次 1 至 500 项、最多 1 MiB。

| op | 其他必填字段 | 用法 |
|---|---|---|
| line | layer, a, b | 两端不同 |
| polyline | layer, points, closed | 点数组。闭合时至少三点，首点无需重复 |
| circle | layer, center, radius | 半径为正 |
| arc | layer, center, radius, start, end | 角度取 0 到 360，沿逆时针旋转，端点不同 |
| text | layer, at, text, height, rotation | 普通单行文字 |
| insert | layer, at, block, scale, rotation | 已确认存在的普通无属性块，统一缩放 |
| move | handle, by | 指定位移 |
| copy | handle, by | 从原位复制 |
| setText | handle, text | 只改 TEXT |
| setLayer | handle, layer | 目标图层需可用 |

坐标是模型 WCS 的二维数字数组 [x,y]。右正上正，by 为非零向量。任务内几何角度为弧度，输出 rotation、start、end 用度。rotation 取 -360 到 360。每条多段线至多 2000 点，合计至多 20000 点。新图层会按需创建，优先复用原图可用图层。单行文字最长 240 字符，禁止字段、控制码和格式代码。

handle 是不带 # 的十六进制字符串，只能取自本次可编辑选择。允许普通 LINE、LWPOLYLINE、CIRCLE、ARC、TEXT 和简单 INSERT。不能直接修改天正专业对象、代理对象、标注、含属性块、布局或外部参照。同一实体只改一次，多次复制放在修改之前。没有选中对象时只能新增。

示例仅用于空白毫米模型。

```json
{"format":"plotnib/1","base":"NEW","title":"新建 4200 × 6600 房间轮廓","operations":[{"op":"polyline","layer":"墙体","points":[[0,0],[4200,0],[4200,6600],[0,6600]],"closed":true}]}
```

按请求返回纯 JSON，不能附加 shell、脚本、路径、删除操作或推测的数据。需要先澄清时不要提交空清单。

## 交接后又有改动

清单沿用生成任务时的原始底图哈希。DWGAPPLY 要求对应的当前保存点且工作区干净。DWGAIMERGE 可以用同图的历史保存点预演清单，限当前模型可用的图层、样式与简单图块。冲突时优先保留当前图，需要采用对方几何时由用户逐项确认。专业对象不降级为普通线。选择 NEW 创建新图时只使用 DWGAPPLY。
