<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { ref, computed, onMounted } from 'vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { dateTime, errorMessage } from '../../shared/display'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiDateRange from '../../shared/components/UiDateRange.vue'
import UiDrawerFilters from '../../shared/components/UiDrawerFilters.vue'
import UiButton from '../../shared/components/UiButton.vue'
const emit = defineEmits<{ close: []; open: [jobId: string, ruleId: string] }>()
const { activeJobs } = useDashboard()
const job = ref(''),
  error = ref(''),
  loading = ref(false)
const dates = ref<[Date | null, Date | null] | null>(null)
const options = computed(() => [
  { label: '全部任务', value: '' },
  ...activeJobs.value.map((j) => ({ label: j.definition.key, value: j.id })),
])
const plan = ref<{
  items: { jobId: string; triggerId: string; name: string; atUtc: string; conflict: boolean }[]
  truncated: boolean
}>({ items: [], truncated: false })
const days = computed(() => {
  const groups = new Map<string, typeof plan.value.items>()
  for (const item of plan.value.items) {
    const key = dateTime(item.atUtc).slice(0, 10)
    const list = groups.get(key) ?? []
    list.push(item)
    groups.set(key, list)
  }
  return groups
})
function resetFilters() {
  job.value = ''
  dates.value = null
  void load()
}
async function load() {
  const [a, b] = dates.value ?? []
  const from = new Date(Math.max(Date.now(), a?.getTime() ?? 0))
  const to = b
    ? new Date(b.getFullYear(), b.getMonth(), b.getDate() + 1)
    : new Date(from.getTime() + 7 * 86400000)
  const params = new URLSearchParams({ from: from.toISOString(), to: to.toISOString() })
  if (job.value) params.set('jobId', job.value)
  loading.value = true
  error.value = ''
  try {
    plan.value = await api('calendar?' + params)
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
onMounted(load)
</script>
<template>
  <UiDrawer title="调度日历" :width="900" @close="emit('close')">
    <UiDrawerFilters title="调度日历" :loading="loading" @reset="resetFilters" @refresh="load">
      <UiSelect
        v-model="job"
        label="按任务筛选"
        :options="options"
        searchable
        :disabled="loading"
        @update:model-value="load"
      />
      <template #date>
        <UiDateRange
          v-model="dates"
          label="计划日期"
          placeholder="计划日期 · 未来 7 天"
          :disabled="loading"
          @update:model-value="load"
        />
      </template>
    </UiDrawerFilters>
    <p>默认未来 7 天，按浏览器时区显示。固定延迟与自定义规则仅展示已确定的下一次。</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="plan.truncated">仅展示每条规则前 500 次、合计最多 5000 次。请缩小范围查看其余计划。</p>
    <UiLoading v-if="loading && !days.size" label="正在加载调度日历" />
    <p v-else-if="!error && !days.size">暂无可预览的触发计划</p>
    <div class="days">
      <section v-for="[date, slots] in days" :key="date">
        <strong>{{ date }} · {{ slots.length }} 次</strong>
        <div class="stack">
          <UiButton
            v-for="slot in slots"
            :key="slot.triggerId + slot.atUtc"
            :variant="slot.conflict ? 'danger' : 'quiet'"
            @click="emit('open', slot.jobId, slot.triggerId)"
          >
            {{ dateTime(slot.atUtc).slice(11) }} {{ slot.conflict ? '冲突 · ' : ''
            }}{{ options.find((o) => o.value === slot.jobId)?.label }} · {{ slot.name }}
          </UiButton>
        </div>
      </section>
    </div>
  </UiDrawer>
</template>
<style scoped>
.days {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(290px, 100%), 1fr));
  gap: 12px;
}
section {
  border-radius: 12px;
  border: 1px solid var(--line);
  padding: 14px;
  font-size: 13px;
  min-width: 0;
}
.stack {
  display: grid;
  justify-items: start;
  max-height: 270px;
  overflow: auto;
  margin-top: 10px;
}
p {
  font-size: 13px;
  color: var(--secondary);
  margin: 12px 0;
}
</style>
