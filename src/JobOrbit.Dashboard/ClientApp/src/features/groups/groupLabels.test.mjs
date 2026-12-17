import assert from 'node:assert/strict'
import test from 'node:test'
import { groupLabel, groupOption } from './groupLabels.ts'

test('默认分组使用中文名称，选择和筛选仍提交原始标识', () => {
  assert.deepEqual(groupOption('default'), { label: '默认分组', value: 'default' })
  for (const id of ['业务示例', 'Default', 'default-test']) {
    assert.deepEqual(groupOption(id), { label: id, value: id })
  }
})

test('已有同名中文分组仍可单独选择', () => {
  assert.notEqual(groupLabel('默认分组'), groupLabel('default'))
  assert.equal(groupOption('默认分组').value, '默认分组')
})
