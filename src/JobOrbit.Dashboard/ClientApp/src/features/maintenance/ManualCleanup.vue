<script setup lang="ts">
import { onMounted, ref, shallowRef, watch } from 'vue'
import { ScanSearch, ShieldAlert, Table2 } from '@lucide/vue'
import UiButton from '../../shared/components/UiButton.vue'
import CleanupProgress from './CleanupProgress.vue'
import { categoryIcons } from './categoryIcons'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiField from '../../shared/components/UiField.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import { useDashboard } from '../../shared/dashboard'
import { api } from '../../shared/api'
import { dateTime, errorMessage } from '../../shared/display'
import type {
  Category,
  MaintenancePreview,
  MaintenanceStatus,
  MaintenanceRun,
  MaintenanceTable,
  RetentionPolicy,
} from './maintenance'

const props = defineProps<{
  choices: readonly Category[]
  source?: MaintenanceTable
  state: MaintenanceStatus
  policy: RetentionPolicy
}>()
const emit = defineEmits<{ close: []; done: [row: MaintenanceRun] }>()
const { busy, maintenanceProgress } = useDashboard()
const category = shallowRef(props.choices[0])
const days = ref(props.policy[category.value.key] || category.value.suggest || 90)
const archive = ref(category.value.archive && props.policy.archive)
const preview = shallowRef<MaintenancePreview>()
const loading = ref(false)
const submitting = ref(false)
const error = ref('')
// 分类、期限和归档任一变化都会使原预览失效。仅接受最后一次选择对应的返回值。
let requestId = 0
watch(
  [category, days, archive, () => props.state.version],
  () => {
    requestId++
    preview.value = undefined
    loading.value = false
    error.value = ''
  },
  { flush: 'sync' },
)
function choose(next: Category) {
  if (category.value.key === next.key || busy.value || props.state.running) return
  category.value = next
  days.value = props.policy[next.key] || next.suggest || 90
  archive.value = next.archive && props.policy.archive
  void estimate()
}
onMounted(estimate)
async function estimate() {
  if (loading.value || props.state.running) return
  preview.value = undefined
  loading.value = true
  error.value = ''
  const id = ++requestId
  try {
    const result = await api<MaintenancePreview>('maintenance/preview', 'POST', {
      category: category.value.value,
      days: days.value,
      archive: category.value.archive && archive.value,
    })
    if (id === requestId) preview.value = result
  } catch (e) {
    if (id === requestId) error.value = errorMessage(e)
  } finally {
    if (id === requestId) loading.value = false
  }
}
async function clean() {
  const current = preview.value
  if (!current?.item.count) throw new Error('请先预览清理范围')
  // 只提交服务端签发的标识，不重新计算截止时间。
  submitting.value = true
  maintenanceProgress.value = undefined
  try {
    emit('done', await api<MaintenanceRun>('maintenance/clean/' + current.id, 'POST'))
  } catch (e) {
    submitting.value = false
    preview.value = undefined
    throw e
  }
}
</script>
<template>
  <UiDialog
    :title="'手动清理 · ' + category.label"
    :width="choices.length > 2 ? 660 : 560"
    :reset-on="category.value"
    action="确认清理"
    danger
    :submit="clean"
    :confirm-disabled="
      !preview?.item.count ||
      loading ||
      state.running ||
      (!!maintenanceProgress && maintenanceProgress.success == null)
    "
    @close="emit('close')"
  >
    <CleanupProgress
      v-if="maintenanceProgress && (submitting || maintenanceProgress.success == null)"
      :progress="maintenanceProgress"
    />
    <div v-else-if="submitting" class="estimate" role="status">正在提交清理请求…</div>
    <div v-else class="manual">
      <div v-if="choices.length > 1" class="choices" role="group" aria-label="清理分类">
        <UiButton
          v-for="option in choices"
          :key="option.key"
          :icon="categoryIcons[option.key]"
          variant="quiet"
          :aria-pressed="category.key === option.key"
          :class="{ selected: category.key === option.key }"
          :disabled="busy || state.running"
          @click="choose(option)"
        >
          {{ option.label }}
        </UiButton>
      </div>
      <div class="fields">
        <div class="source">
          <strong>
            <Table2 :size="16" />
            {{ source?.name ?? category.label }}
          </strong>
          <span v-if="source">
            {{ state.inMemory ? '集合' : '全表' }}共 {{ source.rows.toLocaleString() }} 条
          </span>
          <span v-else>所有任务</span>
        </div>
        <UiField label="保留天数">
          <UiNumber
            v-model="days"
            label="保留天数"
            :min="1"
            :max="36500"
            :disabled="loading || busy"
          />
        </UiField>
      </div>
      <p>{{ category.hint }}。本次操作覆盖所有任务，不改变自动清理策略。</p>
      <UiCheck v-if="category.archive" v-model="archive" label="先归档" :disabled="loading || busy">
        先归档并校验，再清理在线明细
      </UiCheck>
      <div class="estimate">
        <div>
          <strong v-if="preview" role="status">
            {{
              preview.item.count
                ? '预计清理 ' + preview.item.count.toLocaleString() + ' 条'
                : '没有符合条件的数据'
            }}
          </strong>
          <strong v-else role="status">
            {{ loading ? '正在统计符合条件的数据…' : '清理范围预览' }}
          </strong>
          <small v-if="preview">
            {{ dateTime(preview.item.beforeUtc) }} 之前 · {{ category.label }}
          </small>
          <small v-else>预览只统计数量，不会移除数据</small>
        </div>
        <UiButton
          :icon="ScanSearch"
          :loading="loading"
          :disabled="busy || loading || state.running"
          @click="estimate"
        >
          {{ preview ? '重新预览' : '预览清理' }}
        </UiButton>
      </div>
      <p v-if="error" class="warning" role="alert">{{ error }}</p>
      <p v-if="preview?.item.count" class="warning" role="alert">
        <ShieldAlert :size="18" />
        {{
          archive ? '归档仅用于查询，不能直接恢复在线记录。' : '清理后无法撤销。'
        }}确认后刷新页面不会中止清理。预览有效期至 {{ dateTime(preview.expiresAtUtc) }}。
      </p>
    </div>
  </UiDialog>
</template>
<style scoped>
.manual {
  display: grid;
  gap: 16px;
  color: var(--secondary);
  font-size: 13px;
  line-height: 1.65;
}
.choices {
  display: flex;
  flex-wrap: wrap;
  padding: 4px;
  gap: 4px;
  border-radius: 10px;
  background: var(--canvas);
}
.choices .es-button {
  flex: 1 0 auto;
  white-space: nowrap;
  gap: 6px;
  padding-inline: 9px;
  height: 34px;
  min-height: 34px;
}
.choices .es-button.selected {
  color: var(--primary);
  font-weight: 600;
  background: var(--surface);
  border-color: var(--line);
  box-shadow: var(--panel-shadow);
}
.fields {
  display: grid;
  grid-template-columns: minmax(0, 1fr) 144px;
  align-items: center;
  gap: 16px;
}
.source strong {
  display: flex;
  align-items: center;
  gap: 7px;
  color: var(--text);
  font-size: 15px;
  overflow-wrap: anywhere;
}
.source svg {
  color: var(--primary);
}
.source span {
  display: block;
  margin-top: 3px;
  font-size: 12px;
}
.estimate,
.warning {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 14px 16px;
  border-radius: 10px;
}
.estimate {
  justify-content: space-between;
  background: var(--canvas);
  flex-wrap: wrap;
}
.estimate strong {
  display: block;
  color: var(--text);
  font-size: 15px;
}
.estimate small {
  display: block;
  font-size: 12px;
  margin-top: 4px;
}
.warning {
  background: var(--warning-soft);
  color: var(--warning);
}
.warning svg {
  flex: none;
}
@media (max-width: 510px) {
  .fields {
    grid-template-columns: 1fr;
  }
}
</style>
