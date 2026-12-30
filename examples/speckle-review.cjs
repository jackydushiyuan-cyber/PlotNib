'use strict'
// Offline examples for the Speckle design review. No upstream code, CAD, network or file I/O.
// Predicates only. Actual conversion, viewport filtering, transactions and name sanitization
// are deliberately out of scope. The source locations are in the round 10 review.
const assert = require('node:assert/strict')
let checks = 0
function check(label, actual, expected) {
  assert.deepStrictEqual(actual, expected, label)
  console.log('PASS', ++checks, label, JSON.stringify(actual))
}

// Pre-clean membership only, for already sanitized, simple, case-sensitive strings.
const stamp = (project, model) => 'SPK-' + project + '-' + model + '-'
const token = stamp('Demo', 'Plan')
const candidates = layers => layers.filter(name => name.includes(token))
check('普通图层', candidates(['A-WALL','A-NOTE','SPK-Demo-Roof-01']), [])
check('接收层上的人工标注也会命中', candidates(['SPK-Demo-Plan-notes']), ['SPK-Demo-Plan-notes'])
check('标记位于名称中部仍命中', candidates(['copy-SPK-Demo-Plan-01']), ['copy-SPK-Demo-Plan-01'])
check('短模型名会匹配长模型名', candidates([stamp('Demo','Plan-East') + 'wall']), ['SPK-Demo-Plan-East-wall'])
check('项目名与模型名的分隔符可能歧义', stamp('A-B','C') === stamp('A','B-C'), true)

// Single visible leaf per side, no ancestor ID, no spatial filtering.
// This represents the public viewer's id/applicationId classification only.
const classify = (a,b) => a.id === b.id ? '未变' :
  a.app && a.app === b.app ? '修改' : '删除并新增'
const original = {id:'old', app:'26'}
check('内容标识相同', classify(original,{id:'old',app:'26'}), '未变')
check('同一来源标识有新内容', classify(original,{id:'new',app:'26'}), '修改')
check('重建后来源标识也变了', classify(original,{id:'new',app:'42'}), '删除并新增')
check('没有来源标识', classify({id:'a'},{id:'b'}), '删除并新增')
check('跨图误配示例，两个独立图纸恰好都是句柄 26', classify(original,{id:'other',app:'26'}), '修改')
check('引入图纸范围后避免上述误配',
  classify({id:'old',app:'01/26'},{id:'other',app:'03/26'}),'删除并新增')

// Lower-bound cost illustration in USD, not a billing estimator.
const monthly = 730 * 0.03350571 + 30 * 0.10 + (730 - 1) * 0.005
check('按文档假设估算整月基础费用 USD', Number(monthly.toFixed(2)),31.10)
console.log(checks+' 项离线推演通过。未调用 Speckle 或 AutoCAD。')
