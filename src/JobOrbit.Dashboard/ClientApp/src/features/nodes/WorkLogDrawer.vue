<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { computed, onMounted, ref, shallowRef } from 'vue'
import { CircleCheck, TriangleAlert, CircleX, Clock3 } from '@lucide/vue'
import { api } from '../../shared/api'
import { contains, dateTime, clock, errorMessage } from '../../shared/display'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiFilterActions from '../../shared/components/UiFilterActions.vue'

/** 只接收后端生成的阶段摘要，不读取用户任务参数或底层异常。 */
interface Entry {
  sequence: number
  atUtc: string
  level: 'Information' | 'Warning' | 'Error'
  stage: string
  message: string
  durationMs: number | null
}
const states = {
  pending: '待确认',
  starting: '启动中',
  retry: '待重试',
  ready: '已就绪',
  failed: '启动失败',
  cancelled: '已取消',
}
interface Run {
  id: string
  startedAtUtc: string
  state: keyof typeof states
  omitted: number
  entries: Entry[]
}
defineEmits<{ close: [] }>()
const runs = shallowRef<Run[]>([])
const selected = ref('')
const search = ref('')
const stage = ref('')
const loading = ref(false)
const error = ref('')
const current = computed(() => runs.value.find((r) => r.id === selected.value))
const choices = computed(() =>
  runs.value.map((r, index) => ({
    label: (index ? '' : '本次启动 · ') + dateTime(r.startedAtUtc) + ' · ' + states[r.state],
    value: r.id,
  })),
)
const entries = computed(() => current.value?.entries ?? [])
const stages = computed(() => [
  { label: '全部阶段', value: '' },
  ...Array.from(new Set(entries.value.map((e) => e.stage)), (label) => ({ value: label, label })),
])
const filtered = computed(() =>
  entries.value.filter(
    (e) =>
      (!stage.value || e.stage === stage.value) &&
      contains(e.stage + ' ' + e.message, search.value),
  ),
)
const issues = computed(() => entries.value.filter((e) => e.level !== 'Information').length)
function reset() {
  stage.value = search.value = ''
}
async function load() {
  loading.value = true
  error.value = ''
  try {
    runs.value = await api<Run[]>('work-log')
    if (!current.value) {
      selected.value = runs.value[0]?.id ?? ''
      reset()
    }
  } catch (e) {
    runs.value = []
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
onMounted(load)
</script>
<template>
  <UiDrawer title="工作日志 · 当前节点" :width="780" @close="$emit('close')">
    <div class="work-log">
      <div class="run">
        <UiSelect
          v-model="selected"
          label="启动记录"
          :options="choices"
          :disabled="loading"
          @update:model-value="reset"
        />
        <UiFilterActions
          title="工作日志"
          :loading="loading"
          :busy="loading"
          @reset="reset"
          @refresh="load"
        />
      </div>
      <p v-if="error" class="es-alert" role="alert">{{ error }}</p>
      <template v-else-if="current">
        <div class="summary">
          <div>
            <Clock3 :size="16" />
            启动 ID
            <code>{{ current.id }}</code>
          </div>
          <span :class="{ attention: issues }">
            {{ entries.length }} 条记录 · {{ issues }} 条警告或错误
          </span>
        </div>
        <div class="find">
          <UiInput
            v-model="search"
            label="搜索工作日志"
            placeholder="搜索程序集、处理器或任务标识"
            search
          />
          <UiSelect v-model="stage" label="启动阶段" :options="stages" />
        </div>
        <p v-if="current.omitted" class="attention">
          本次记录较多，已省略中间 {{ current.omitted }} 条。
        </p>
        <ol v-if="filtered.length" aria-label="启动时间线">
          <li v-for="e in filtered" :key="e.sequence" :class="e.level">
            <time>{{ clock(new Date(e.atUtc)) }}</time>
            <component
              :is="
                e.level === 'Error' ? CircleX : e.level === 'Warning' ? TriangleAlert : CircleCheck
              "
              :size="16"
            />
            <strong>{{ e.stage }}</strong>
            <div>
              {{ e.message }}
              <small v-if="e.durationMs != null">{{ e.durationMs || '<1' }} ms</small>
            </div>
          </li>
        </ol>
        <p v-else>没有匹配的工作日志</p>
      </template>
      <UiLoading v-else-if="loading" label="正在读取工作日志" />
    </div>
  </UiDrawer>
</template>
<style scoped>
.work-log {
  container-type: inline-size;
  display: grid;
  gap: 15px;
  grid-template-columns: minmax(0, 1fr);
  color: var(--secondary);
  font-size: 13px;
}
.find,
.run {
  display: grid;
  grid-template-columns: minmax(0, 1fr) auto;
  gap: 12px;
  align-items: center;
}
.find {
  grid-template-columns: minmax(0, 1fr) minmax(112px, 26%);
}
.summary,
.summary div {
  display: flex;
  align-items: center;
  gap: 7px;
  flex-wrap: wrap;
}
.summary {
  justify-content: space-between;
  padding: 13px;
  background: var(--tint);
  border-radius: 10px;
  font-size: 12px;
}
code {
  color: var(--primary);
  overflow-wrap: anywhere;
}
ol {
  list-style: none;
  padding: 0;
  margin: 0;
}
li {
  display: grid;
  align-items: baseline;
  gap: 10px;
  grid-template-columns: 56px 16px 38px minmax(0, 1fr);
  padding: 10px 0;
  position: relative;
  line-height: 21px;
}
li:not(:last-child)::after {
  content: '';
  width: 1px;
  position: absolute;
  inset: 31px auto -10px 74px;
  background: var(--line);
}
li svg {
  align-self: start;
  margin-top: 3px;
  color: var(--green);
}
li div {
  overflow-wrap: anywhere;
}
li strong {
  font-weight: 600;
  color: var(--text);
}
.attention,
.Warning,
.Warning svg {
  color: var(--warning);
}
.Error,
.Error svg {
  color: var(--danger);
}
time,
small {
  font-size: 12px;
  color: var(--muted);
  white-space: nowrap;
}
small {
  margin-left: 6px;
  background: var(--canvas);
  padding: 2px 5px;
  border-radius: 4px;
}
@container (max-width:490px) {
  li {
    grid-template-columns: 56px 16px auto;
    row-gap: 4px;
  }
  li div {
    grid-column: 3;
  }
  .run {
    gap: 5px;
  }
}
</style>
