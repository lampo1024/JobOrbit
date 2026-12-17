import test from 'node:test'
import assert from 'node:assert/strict'
import { pages, pageAllowed, parseRoute, routeHash } from './routes.ts'

test('每个菜单都有唯一地址，刷新和直达保留宿主基础路径及查询参数', () => {
  const base = 'https://example.test/ops/scheduler/?host=local'
  assert.equal(new Set(pages.map((p) => routeHash(p))).size, pages.length)
  assert.equal(parseRoute('#/delayed-plans').page, 'delayed-plans')
  assert.equal(parseRoute('#/live-log').page, 'live-log')
  for (const page of pages) {
    const url = new URL(routeHash(page), base)
    assert.equal(url.href.split('#')[0], base)
    assert.deepEqual(parseRoute(url.hash), { page, maintenancePolicy: false })
  }
  assert.deepEqual(parseRoute('#/maintenance/policy'), {
    page: 'maintenance',
    maintenancePolicy: true,
  })
  assert.equal(routeHash('maintenance', true), '#/maintenance/policy')
  assert.equal(parseRoute('#/active/').page, 'active')
})
test('非法地址回概览，直达受限菜单与侧栏使用相同权限', () => {
  for (const hash of [
    '',
    '#/',
    '#/__proto__',
    '#/unknown',
    '#/jobs/create',
    '#/maintenance/clean',
    '#/history?delete=1',
  ])
    assert.equal(parseRoute(hash).page, 'overview')
  const scoped = { global: false, permissions: ['*'] }
  for (const page of ['settings', 'maintenance', 'workflows', 'nodes'])
    assert.equal(pageAllowed(page, scoped), false)
  assert.equal(pageAllowed('jobs', scoped), true)
  assert.equal(pageAllowed('maintenance', { global: true, permissions: ['view'] }), false)
  assert.equal(pageAllowed('settings', { global: true, permissions: ['delete'] }), false)
  for (const permission of ['admin', 'audit', 'delete', '*'])
    assert.equal(pageAllowed('maintenance', { global: true, permissions: [permission] }), true)
})
