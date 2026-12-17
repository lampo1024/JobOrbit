import test from 'node:test'
import assert from 'node:assert/strict'
import { createPlayback } from './playback.ts'

function timeline(t) {
  t.mock.timers.enable({ apis: ['Date', 'setTimeout'] })
  const seen = []
  const player = createPlayback((step) => seen.push(step.id))
  return { player, seen }
}
const steps = [
  { id: 1, state: 'running', percent: 3 },
  { id: 2, state: 'running', percent: 20, targetVersion: 8 },
  { id: 3, state: 'running', percent: 76 },
  { id: 4, state: 'ready', percent: 100 },
]

test('同一批到达的初始化步骤逐条展示，不直接跳到完成', (t) => {
  const { player, seen } = timeline(t)
  player.receive(steps, false)
  assert.deepEqual(seen, [1])
  t.mock.timers.tick(1050)
  assert.deepEqual(seen, [1, 2])
  t.mock.timers.tick(880)
  assert.deepEqual(seen, [1, 2, 3])
  t.mock.timers.tick(1350)
  assert.deepEqual(seen, [1, 2, 3, 4])
})

test('没有收到事件时不模拟进度，出错和重试会清掉旧的队列', (t) => {
  const { player, seen } = timeline(t)
  player.receive(steps.slice(0, 1), false)
  t.mock.timers.tick(8000)
  assert.deepEqual(seen, [1])
  player.receive(steps.slice(1, 3), false)
  player.receive([{ id: 4, state: 'retry' }], false)
  player.receive(steps.slice(0, 1), false)
  t.mock.timers.tick(8000)
  assert.deepEqual(seen, [1, 2, 4, 1])
})

test('重连、跳过动画和组件卸载不会残留延迟回调', (t) => {
  const { player, seen } = timeline(t)
  player.receive(steps, false)
  player.skip()
  player.receive(steps, true)
  player.receive(steps, false)
  player.stop()
  t.mock.timers.tick(8000)
  assert.deepEqual(seen, [1, 4, 4, 1])
})
