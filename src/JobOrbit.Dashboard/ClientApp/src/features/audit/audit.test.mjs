import test from 'node:test'
import assert from 'node:assert/strict'
import { auditLimit, auditQuery, mergeAudit } from './audit.ts'

const all = { actor: '', action: '', target: '', dates: null }
const entry = {
  id: 'a',
  actor: '值班员',
  action: '手动执行',
  success: true,
  target: '11111111-aa22-bb33-cc44-555555555555',
  atUtc: new Date(2026, 2, 8, 23, 59, 59, 999).toISOString(),
}

test('查询与推送使用同一账号、动作、对象和包含结束日的本地日期范围', () => {
  const filter = {
    actor: ' 值班员 ',
    action: '手动执行',
    target: entry.target.toUpperCase().replaceAll('-', ''),
    dates: [new Date(2026, 2, 8), new Date(2026, 2, 8)],
  }
  const query = auditQuery(filter, false)
  assert.equal(query.invalid, '')
  assert.equal(new URLSearchParams(query.key).get('actor'), '值班员')
  assert.equal(new URLSearchParams(query.key).get('toUtc'), new Date(2026, 2, 9).toISOString())
  assert.ok(query.matches(entry))
  for (const change of [
    { actor: '其他人' },
    { action: '创建用户' },
    { target: null },
    { atUtc: new Date(2026, 2, 9).toISOString() },
  ])
    assert.ok(!query.matches({ ...entry, ...change }))
  assert.ok(auditQuery({ ...filter, target: '123' }, false).invalid)
  assert.ok(
    auditQuery({ ...filter, dates: [new Date(2026, 2, 9), new Date(2026, 2, 8)] }, false).invalid,
  )
})
test('数据维护抽屉只接受运维批次，普通审计按 ID 增量去重并限制容量', () => {
  const ops = auditQuery(all, true)
  assert.equal(ops.key, 'operations=true')
  assert.ok(!ops.matches(entry))
  assert.ok(ops.matches({ ...entry, operation: { stage: '完成' } }))
  const rows = Array.from({ length: auditLimit }, (_, i) => ({ ...entry, id: String(i) }))
  const result = mergeAudit(
    rows,
    [entry, { ...entry, id: '0', success: false }],
    auditQuery(all, false),
  )
  assert.equal(result.length, auditLimit)
  assert.equal(result[0].success, false)
  assert.equal(result[1].id, entry.id)
  assert.equal(new Set(result.map((row) => row.id)).size, auditLimit)
  assert.equal(mergeAudit(rows, [entry], ops), rows)
})
