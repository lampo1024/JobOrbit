import test from 'node:test'
import assert from 'node:assert/strict'
import { memorySize, mergeResources, trace, uptime } from './hostResources.ts'

const sample = (seconds, cpuPercent = 0) => ({
  atUtc: new Date(seconds * 1000).toISOString(),
  cpuPercent,
})

test('合并重连基线和并发推送，按时间排序、去重并限制缓存', () => {
  const history = Array.from({ length: 45 }, (_, i) => sample(i * 5))
  const merged = mergeResources(history, [sample(225), sample(220), sample(215)])
  assert.equal(merged.length, 25)
  assert.deepEqual(merged[0], sample(105))
  assert.deepEqual(merged.at(-1), sample(225))
  assert.deepEqual(mergeResources(merged, [sample(250)]), [sample(250)])
  assert.deepEqual(mergeResources([], []), [])
})
test('首个 CPU 样本和缺测段不伪造数值，真实空闲保留零值', () => {
  assert.deepEqual(trace([sample(0, null)], 'cpuPercent'), [])
  const points = trace([sample(0, 100), sample(5, null), sample(10), sample(15, 0.5)], 'cpuPercent')
  assert.equal(points.length, 2)
  assert.deepEqual(points[1], { x: 117, y: 33.5 })
  assert.equal(points[0].y, 35)
  assert.ok(points[0].x > 110)
})
test('内存及运行时长按边界换算', () => {
  assert.deepEqual(memorySize(null), ['—', ''])
  assert.deepEqual(memorySize(10 * 1024 ** 2), ['10.0', 'MiB'])
  assert.deepEqual(memorySize(1024 ** 3), ['1.00', 'GiB'])
  assert.equal(uptime(59), '59 秒')
  assert.equal(uptime(3600), '1 小时 0 分')
  assert.equal(uptime(90000), '1 天 1 小时')
})
