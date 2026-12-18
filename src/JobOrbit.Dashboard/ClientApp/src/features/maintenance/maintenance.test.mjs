import test from 'node:test'
import assert from 'node:assert/strict'
import {
  categories,
  categoryName,
  changes,
  validate,
  daysText,
  activeRules,
  total,
  tableCategories,
  totalRows,
  progressPercent,
  tieredPolicy,
  retentionSummary,
} from './maintenance.ts'

test('清理按钮仅属于对应的数据表，执行日志和消息分类不会重复累计行数', () => {
  const tables = [
    { name: 'es_executions', rows: 32 },
    { name: 'es_management', rows: 9 },
    { name: 'es_archive', rows: 4 },
  ]
  assert.equal(totalRows(tables), 45)
  for (const prefix of ['', 'es_']) {
    const keys = (name) => tableCategories(prefix + name, categories).map((c) => c.key)
    assert.deepEqual(keys('management'), ['alerts', 'audit', 'spaceSamples'])
    assert.deepEqual(keys('operation_logs'), ['operationLogs'])
    assert.deepEqual(keys('executions'), ['logs', 'success', 'failure', 'deadLetter', 'other'])
    assert.deepEqual(keys('archive'), ['archiveCopies'])
    assert.deepEqual(keys('event_receipts'), ['eventReceipts'])
    assert.deepEqual(keys('workflows'), ['workflowRuns'])
    for (const name of ['archive_clock', 'jobs', 'retired_keys', 'schema_history', 'unknown'])
      assert.deepEqual(keys(name), [])
  }
  const noAlerts = categories.filter((c) => c.key !== 'alerts')
  assert.deepEqual(
    tableCategories('es_management', noAlerts).map((c) => c.key),
    ['audit', 'spaceSamples'],
  )
})

test('无总量时不虚构百分比，事务完成前不显示 100%', () => {
  const manual = { expected: 2000, processed: 500 }
  assert.equal(progressPercent(manual), 25)
  assert.equal(progressPercent({ ...manual, processed: 2000 }), 99)
  assert.equal(progressPercent({ ...manual, success: true }), 100)
  assert.equal(progressPercent({ ...manual, success: false }), 25)
  assert.equal(progressPercent({ expected: null, processed: 1200 }), null)
})

test('宿主按名称或数值输出枚举时，进度与记录显示同一分类', () => {
  assert.equal(categoryName('DeadLetter'), categoryName(3))
  assert.equal(categoryName('Alerts'), '告警消息')
  assert.equal(categoryName('All'), '全部终态')
})

const defaults = {
  enabled: false,
  archive: false,
  intervalHours: 24,
  success: 0,
  failure: 0,
  deadLetter: 0,
  other: 0,
  audit: 0,
  logs: 0,
  alerts: 0,
  archiveCopies: 0,
  eventReceipts: 0,
  workflowRuns: 0,
  operationLogs: 0,
  spaceSamples: 0,
}

test('分类标识与存储枚举对应，只对执行明细提供归档', () => {
  assert.deepEqual(
    categories.map((c) => c.value).sort((a, b) => a - b),
    [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12],
  )
  assert.deepEqual(
    categories.filter((c) => c.archive).map((c) => c.value),
    [1, 2, 3, 4],
  )
  assert.equal(categories.find((c) => c.key === 'alerts').value, 7)
})
test('冷热分层只更新草稿，已有期限和事件去重策略不变', () => {
  const next = tieredPolicy({ ...defaults, success: 14 })
  assert.equal(next.archive, true)
  assert.equal(next.enabled, true)
  assert.equal(next.success, 14)
  assert.equal(next.archiveCopies, 90)
  assert.equal(next.operationLogs, 90)
  assert.equal(next.eventReceipts, 0)
  assert.equal(next.workflowRuns, 0)
  assert.equal(defaults.archive, false)
})

test('不同表的期限独立，空间采样、告警和审计共表时分别显示生效期限', () => {
  const p = {
    ...defaults,
    enabled: true,
    audit: 180,
    alerts: 30,
    operationLogs: 90,
    spaceSamples: 7,
  }
  assert.equal(
    retentionSummary('es_management', categories, p),
    '告警消息 30 天 · 操作审计 180 天 · 空间采样 7 天',
  )
  assert.equal(retentionSummary('es_operation_logs', categories, p), '90 天')
  assert.equal(retentionSummary('operation_logs', categories, defaults), '自动清理已关闭')
  assert.equal(retentionSummary('archive', categories, p), '不清理')
  assert.equal(retentionSummary('es_owner', categories, p), '—')
  assert.match(validate({ ...p, operationLogs: -1 }), /保留天数/)
})

test('零天跳过该类，开启前至少为一类设置正数天数', () => {
  assert.equal(validate(defaults), '')
  assert.match(validate({ ...defaults, enabled: true }), /至少/)
  assert.equal(validate({ ...defaults, enabled: true, logs: 1, intervalHours: 168 }), '')
  for (const hours of [0, 169, 0.1])
    assert.match(validate({ ...defaults, intervalHours: hours }), /间隔/)
  for (const days of [-1, 1.2, 36501])
    assert.match(validate({ ...defaults, alerts: days }), /保留天数/)
})
test('策略预览只列出改动，自动清理分类和处理总数均按实际范围计算', () => {
  const policy = { ...defaults, enabled: true, alerts: 7, audit: 90 }
  assert.equal(daysText(0), '不清理')
  assert.deepEqual(
    activeRules(policy).map((c) => c.key),
    ['alerts', 'audit'],
  )
  assert.deepEqual(
    changes(defaults, policy).map((c) => c.after),
    ['开启', '7 天', '90 天'],
  )
  assert.equal(total({ items: [{ count: 520 }, { count: 3 }] }), 523)
})
