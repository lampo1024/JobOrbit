import { computed, ref, type Ref } from 'vue'
import type { HysTableFilters, HysTableColumn } from 'hys-ui'
import { concurrencyPolicies, jobStatuses, type Job } from '../../shared/models'
import { contains, jobState, policyLabel, statusOptions } from '../../shared/display'
import { concurrencyLabels } from './policies'
import { groupLabel, groupOption } from '../groups/groupLabels'

// 列菜单和批量勾选都以同一组字段读取函数为准。枚举先转为与界面一致的选项值。
const fields = {
  group: (job: Job) => job.definition.group,
  handler: (job: Job) => job.definition.handlerKey,
  status: (job: Job) => jobState(job.status),
  policy: (job: Job) =>
    policyLabel(job.definition.concurrency, concurrencyPolicies, concurrencyLabels),
}
type Column = keyof typeof fields
const keys = Object.keys(fields) as Column[]

/**
 * 统一任务列表的搜索、列筛选与窄屏筛选，选项来自未过滤的全集，避免切换条件时丢失可选项。
 * @param jobs 当前宿主返回的任务集合。
 * @returns 表头列、查询条件、可见任务及重置方法。
 */
export function useJobFilters(jobs: Ref<Job[]>) {
  const query = ref('')
  const tag = ref('')
  const tags = computed(() =>
    [...new Set(jobs.value.flatMap((job) => job.definition.tags ?? []))]
      .sort((a, b) => a.localeCompare(b, 'zh-CN'))
      .map((value) => ({ label: value, value })),
  )
  const filters = ref<HysTableFilters>({})
  const searched = computed(() =>
    jobs.value.filter(
      ({ definition: d }) =>
        (!tag.value || d.tags?.includes(tag.value)) &&
        contains(
          [
            d.key,
            d.name,
            d.group,
            groupLabel(d.group),
            d.handlerKey,
            d.owner,
            ...(d.tags ?? []),
          ].join(' '),
          query.value,
        ),
    ),
  )
  const filtered = computed(() =>
    searched.value.filter((job) =>
      keys.every((key) => {
        const values = filters.value[key]
        return !values?.length || values.includes(fields[key](job))
      }),
    ),
  )
  function choice(key: Column) {
    return computed({
      get: () => String(filters.value[key]?.[0] ?? ''),
      set: (value: string) => {
        filters.value = { ...filters.value, [key]: value ? [value] : [] }
      },
    })
  }
  const state = choice('status'),
    group = choice('group'),
    handler = choice('handler'),
    policy = choice('policy')
  function values(key: Column) {
    const choices = new Set(jobs.value.map(fields[key]))
    return Array.from(choices)
      .sort((a, b) => a.localeCompare(b, 'zh-CN'))
      .map((value) => (key === 'group' ? groupOption(value) : { value, label: value }))
  }
  const options = computed(() => ({
    group: values('group'),
    handler: values('handler'),
    status: statusOptions(jobStatuses).slice(1),
    policy: concurrencyLabels.map((label) => ({ value: label, label })),
  }))
  function column(key: Column, label: string, minWidth: number): HysTableColumn<Job> {
    const choices = options.value[key]
    return {
      key,
      label,
      minWidth,
      filterable: true,
      filters: choices,
      filterMultiple: key !== 'status',
      filterSearch: choices.length > 6,
      filterMethod: (value, row) => fields[key](row) === value,
    }
  }
  const filterColumns = computed(() => [
    column('group', '分组', 82),
    column('handler', '处理器', 92),
    column('status', '状态', 88),
    column('policy', '并发策略', 99),
  ])
  function resetFilters() {
    tag.value = ''
    query.value = ''
    filters.value = {}
  }
  return {
    query,
    tag,
    tags,
    filters,
    filtered,
    searched,
    options,
    state,
    group,
    handler,
    policy,
    filterColumns,
    resetFilters,
  }
}
