<script setup lang="ts">
import UiEmpty from '../../shared/components/UiEmpty.vue'
import { computed, defineAsyncComponent, onDeactivated, ref, shallowRef } from 'vue'
import {
  Archive,
  ArrowLeft,
  Clock3,
  Eraser,
  History,
  RotateCcw,
  Save,
  ShieldCheck,
  Settings2,
  WandSparkles,
} from '@lucide/vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import UiMetricGrid from '../../shared/components/UiMetricGrid.vue'
import UiMetricCard from '../../shared/components/UiMetricCard.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiSwitch from '../../shared/components/UiSwitch.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import { api } from '../../shared/api'
import { dateTime } from '../../shared/display'
import { usePage, useDashboardChange } from '../../shared/dashboard'
import ManualCleanup from './ManualCleanup.vue'
import { categoryIcons } from './categoryIcons'
import CleanupProgress from './CleanupProgress.vue'
import MaintenanceTables from './MaintenanceTables.vue'
import {
  activeRules,
  categories,
  categoryName,
  changes,
  daysText,
  tableCategories,
  tieredPolicy,
  total,
  totalRows,
  validate,
  type Category,
  type MaintenanceInventory,
  type MaintenanceTable,
  type MaintenanceRun,
  type MaintenanceStatus,
  type RetentionPolicy,
} from './maintenance'

const state = shallowRef<MaintenanceStatus>()
const base = shallowRef<MaintenanceStatus>()
const draft = ref<RetentionPolicy>()
const inventory = shallowRef<MaintenanceInventory>()
const manual = shallowRef<{ choices: Category[]; source?: MaintenanceTable }>()
const OperationLogDrawer = defineAsyncComponent(() => import('../audit/OperationLogDrawer.vue'))
const showOperations = ref(false)
const history = ref(false)
const automatic = ref(false)
onDeactivated(() => {
  automatic.value = false
  showOperations.value = false
})
const review = shallowRef<{
  version: number
  from: RetentionPolicy
  to: RetentionPolicy
  reset: boolean
}>()
const {
  busy,
  confirmDiscard,
  can,
  allows,
  navigate,
  maintenancePolicy: showPolicy,
  maintenanceProgress,
} = usePage(async () => {
  const before = maintenanceProgress.value
  const current = await api<MaintenanceStatus>('maintenance')
  accept(current)
  // 首次直达和断线恢复时以状态快照补齐进度，读取期间收到的新帧优先。
  if (before === maintenanceProgress.value)
    maintenanceProgress.value = current.progress ?? undefined
  // 数量是按需读取的快照。策略推送只更新策略，清理完成后沿用服务端的批量变更通知重建快照。
  inventory.value = await api<MaintenanceInventory | undefined>('maintenance/tables')
})
const rows = computed(() =>
  categories.filter(
    (c) =>
      (c.key !== 'alerts' || state.value?.supportsAlerts) &&
      (c.value < 8 || state.value?.supportsTiering),
  ),
)
const running = computed(() =>
  maintenanceProgress.value ? maintenanceProgress.value.success == null : !!state.value?.running,
)
const editable = computed(() => state.value?.configurable && can('admin') && can('delete'))
const manualAllowed = computed(() => state.value?.classified && can('delete'))
// 保留分类对象本身，手动清理需要用它匹配底层的数据表。
const policyRows = computed(() => {
  const items = rows.value.map((category) => ({
    id: category.key,
    category,
    source: inventory.value?.tables.find((t) =>
      tableCategories(t.name, rows.value).includes(category),
    )?.name,
  }))
  // 同一张表的分类放在一起，便于同时核对审计、告警与采样的不同保留期。
  return items.sort((a, b) => (a.source ?? '').localeCompare(b.source ?? ''))
})
const policyColumns = computed(() => [
  ...(inventory.value
    ? [{ key: 'source', label: state.value?.inMemory ? '集合名称' : '数据表', width: 194 }]
    : []),
  { key: 'category', label: '数据分类', minWidth: 260 },
  { key: 'days', label: '保留天数 · 0 停用', width: 190 },
  ...(manualAllowed.value ? [{ key: 'actions', label: '操作', width: 90 }] : []),
])
const dirty = computed(() =>
  base.value && draft.value ? changes(base.value.policy, draft.value).length : 0,
)
const conflict = computed(() => base.value?.version !== state.value?.version)
const problem = computed(() => (draft.value ? validate(draft.value) : ''))
const latest = computed(() => state.value?.runs[0])
useDashboardChange(({ maintenance }) => {
  if (maintenance && (!state.value || maintenance.version >= state.value.version))
    accept(maintenance)
})
function revert() {
  if (!state.value) return
  base.value = state.value
  draft.value = { ...state.value.policy }
}
function discardDraft() {
  confirmDiscard('保留策略', dirty.value, revert)
}
function accept(next: MaintenanceStatus, own = false) {
  state.value = next
  if (own || !dirty.value) revert()
}
function suggest() {
  if (!draft.value) return
  // 建议只填空白项，保留已经自定义的天数；不会隐式开启自动清理。
  for (const c of rows.value) if (!draft.value[c.key]) draft.value[c.key] = c.suggest
}
function compare(reset: boolean) {
  if (!state.value || !draft.value || conflict.value) return
  review.value = {
    version: state.value.version,
    from: state.value.policy,
    to: reset ? state.value.defaults : { ...draft.value },
    reset,
  }
}
async function save() {
  const request = review.value
  if (!request || state.value?.version !== request.version)
    throw new Error('策略已变更，请载入最新值后重试')
  const body = request.reset
    ? { version: request.version, reset: true }
    : { version: request.version, policy: request.to }
  accept(await api<MaintenanceStatus>('maintenance/policy', 'POST', body), true)
}
// 从表行进入时列出该表支持的分类，从保留策略进入则直接预览对应的一类。
function openCleanup(choices: Category[], source?: MaintenanceTable) {
  if (!manualAllowed.value || busy.value || running.value || !choices.length) return
  manual.value = {
    choices,
    source:
      source ??
      inventory.value?.tables.find((t) => tableCategories(t.name, rows.value).includes(choices[0])),
  }
}
function completed(row: MaintenanceRun) {
  if (state.value && !state.value.runs.some((x) => x.runId && x.runId === row.runId))
    state.value = { ...state.value, runs: [row, ...state.value.runs].slice(0, 10) }
}
</script>
<template>
  <div class="es-page es-fill-page maintenance">
    <PageHeading title="数据维护">
      <template #status>
        <span v-if="state" class="es-tag">{{ state.inMemory ? '内存模式' : '持久化存储' }}</span>
      </template>
      <UiButton
        v-if="allows('audit')"
        label="操作日志"
        :icon="Archive"
        @click="showOperations = true"
      >
        <span class="optional">操作日志</span>
      </UiButton>
      <UiButton label="清理记录" :icon="History" @click="history = true">
        <span class="optional">清理记录</span>
      </UiButton>
      <UiButton
        v-if="inventory"
        :variant="showPolicy ? 'default' : 'primary'"
        :icon="showPolicy ? ArrowLeft : Settings2"
        @click="navigate('maintenance', { maintenancePolicy: !showPolicy })"
      >
        {{
          showPolicy
            ? state?.inMemory
              ? '返回集合'
              : '返回数据表'
            : '保留策略' + (dirty ? ' (' + dirty + ')' : '')
        }}
      </UiButton>
      <UiButton
        v-if="editable && (showPolicy || !inventory)"
        variant="primary"
        :icon="Save"
        :disabled="busy || !dirty || conflict || !!problem"
        @click="compare(false)"
      >
        保存策略{{ dirty ? ' (' + dirty + ')' : '' }}
      </UiButton>
    </PageHeading>
    <OperationLogDrawer v-if="showOperations" @close="showOperations = false" />
    <template v-if="state && draft">
      <UiMetricGrid aria-label="维护概况">
        <UiMetricCard
          v-if="inventory"
          :label="state.inMemory ? '集合总记录数' : '数据表总行数'"
          :value="totalRows(inventory.tables).toLocaleString()"
        />
        <UiMetricCard
          label="自动清理"
          :value="state.deferredReason ? '等待空闲' : state.policy.enabled ? '已开启' : '已关闭'"
          :tone="state.policy.enabled ? 'green' : 'muted'"
        />
        <UiMetricCard
          label="下次维护检查"
          :value="state.nextAtUtc ? dateTime(state.nextAtUtc) : state.running ? '清理中' : '未安排'"
        />
        <UiMetricCard
          label="最近清理"
          :value="latest ? total(latest) : '暂无记录'"
          :unit="latest ? '条' : undefined"
        />
      </UiMetricGrid>
      <div class="note" v-if="conflict" role="alert">
        其他管理员已更新策略，未保存的内容已保留。
        <UiButton @click="discardDraft">放弃草稿并载入</UiButton>
      </div>
      <div v-if="state.deferredReason" class="note" role="status">
        {{ state.deferredReason }}。本轮已让位，下一次检查会重新判断。
      </div>
      <CleanupProgress v-if="maintenanceProgress" :progress="maintenanceProgress" />
      <MaintenanceTables
        v-if="inventory && !showPolicy"
        :inventory="inventory"
        :categories="rows"
        :policy="state.policy"
        @operations="showOperations = true"
        :in-memory="state.inMemory"
        :manual-allowed="!!manualAllowed"
        :running="running"
        @preview="openCleanup"
      />
      <template v-else-if="inventory || !busy">
        <UiTablePanel fill class="rules" title="保留策略" :count="rows.length">
          <template #filterActions>
            <UiButton
              v-if="editable"
              variant="text"
              :icon="WandSparkles"
              label="填入建议值"
              :disabled="busy || rows.every((c) => !c.suggest || draft?.[c.key])"
              @click="suggest"
            >
              <span class="optional">填入建议值</span>
            </UiButton>
            <UiButton
              v-if="editable"
              variant="quiet"
              :icon="RotateCcw"
              :label="dirty ? '撤销' : '恢复默认'"
              :disabled="busy || (!dirty && !state.overridden)"
              @click="dirty ? discardDraft() : compare(true)"
            >
              <span class="optional">{{ dirty ? '撤销' : '恢复默认' }}</span>
            </UiButton>
          </template>
          <template #tools>
            <UiButton :icon="Settings2" label="自动清理设置" @click="automatic = true">
              <span class="optional">自动清理设置</span>
            </UiButton>
          </template>
          <UiTable
            paginate
            :columns="policyColumns"
            :rows="policyRows"
            :min-width="inventory ? 750 : 550"
          >
            <template #source="{ row }">
              <code>{{ row.source || '—' }}</code>
            </template>
            <template #category="{ row }">
              <div class="identity" :class="{ changed: draft![row.id] !== base?.policy[row.id] }">
                <span class="badge" :class="row.id">
                  <component :is="categoryIcons[row.id]" :size="17" />
                </span>
                <div>
                  <b>{{ row.category.label }}</b>
                  <small>{{ row.category.hint }}</small>
                </div>
              </div>
            </template>
            <template #days="{ row }">
              <div class="period" v-if="editable">
                <UiNumber
                  v-model="draft![row.id]"
                  :label="row.category.label + '保留天数'"
                  :min="0"
                  :max="36500"
                  :disabled="busy"
                />
                <small>天</small>
              </div>
              <span v-else>{{ daysText(state!.policy[row.id]) }}</span>
            </template>
            <template #actions="{ row }">
              <UiButton
                variant="text"
                :disabled="busy || running"
                :icon="Eraser"
                :label="'手动清理' + row.category.label"
                @click="openCleanup([row.category])"
              />
            </template>
            <template #beforePager>
              <footer>
                <ShieldCheck :size="17" />
                {{ problem || '0 天表示不自动清理。运行中的执行、未解决的死信和去重标识将保留。' }}
              </footer>
            </template>
          </UiTable>
        </UiTablePanel>
        <UiDrawer v-if="automatic" title="自动清理设置" @close="automatic = false">
          <div class="side">
            <UiPanel title="自动清理">
              <template #tools>
                <span class="es-tag">V{{ state.version }}</span>
              </template>
              <div class="settings">
                <div class="line">
                  <b>启用自动清理</b>
                  <UiSwitch
                    v-model="draft.enabled"
                    label="启用自动清理"
                    :disabled="!editable || busy"
                  />
                </div>
                <div class="line">
                  <b>清理间隔</b>
                  <div class="period">
                    <UiNumber
                      v-model="draft.intervalHours"
                      :min="1"
                      :max="168"
                      label="清理间隔"
                      :disabled="!editable || busy"
                    />
                    <small>小时</small>
                  </div>
                </div>
                <div class="line">
                  <b>先归档执行明细</b>
                  <UiSwitch
                    v-model="draft.archive"
                    label="先归档执行明细"
                    :disabled="!editable || busy"
                  />
                </div>
                <small>
                  执行明细移入同库冷表。冷数据保留期从实际归档时间开始计算，填 0 则永久保留。
                </small>
                <UiButton
                  v-if="state.supportsTiering"
                  :disabled="busy"
                  @click="draft = tieredPolicy(draft!)"
                >
                  填入冷热分层方案
                </UiButton>
                <small v-if="state.supportsTiering">
                  仅填入草稿，保留已有正数。默认成功、取消和跳过保留 7 天，失败及已解决死信保留 30
                  天，归档副本和操作日志各保留 90 天。保存确认后生效。
                </small>
                <small>
                  实时执行日志按系统参数中的条数保留。启动工作日志每次最多 512
                  条，启用本地文件时保留最近 10 次启动。两者均不占用数据库表。
                </small>
                <div class="info">
                  <Clock3 :size="16" />
                  <span>
                    启用后 1 分钟开始检查。空闲
                    {{ state.idleSeconds ?? 5 }} 秒后才能维护，任务即将到期时暂停。{{
                      state.window ? '低峰窗口 ' + state.window : ''
                    }}
                  </span>
                </div>
                <div class="note" role="alert" v-if="problem">{{ problem }}</div>
                <template v-if="editable">
                  <small>关闭后保留草稿，点击“保存策略”确认生效。</small>
                  <small v-if="state.inMemory">内存模式下，关闭宿主后策略和记录会丢失。</small>
                </template>
                <small v-else>
                  {{
                    state.configurable
                      ? '修改自动清理策略需要全局管理和删除权限。'
                      : '当前存储不支持在线调整清理策略。'
                  }}
                </small>
              </div>
            </UiPanel>
            <UiPanel class="last">
              <div class="line">
                <b>最近一次维护</b>
                <UiButton variant="text" @click="history = true">查看记录</UiButton>
              </div>
              <template v-if="latest">
                <p>
                  {{ latest.automatic ? '自动清理' : '手动清理' }} ·
                  {{
                    latest.paused
                      ? '已让位'
                      : latest.hasMore
                        ? '分批继续'
                        : latest.success
                          ? '已完成'
                          : '已中断'
                  }}
                  · {{ total(latest) }} 条
                </p>
                <small>{{ dateTime(latest.finishedAtUtc) }} · {{ latest.actor }}</small>
              </template>
              <small v-else>执行清理后，这里会显示处理结果和完成时间。</small>
            </UiPanel>
          </div>
        </UiDrawer>
      </template>
      <ManualCleanup
        v-if="manual"
        :state="state"
        :choices="manual.choices"
        :source="manual.source"
        :policy="showPolicy || !inventory ? draft : state.policy"
        @done="completed"
        @close="manual = undefined"
      />
      <UiDialog
        v-if="review"
        :title="review.reset ? '恢复宿主保留策略' : '确认保留策略'"
        :danger="review.to.enabled"
        :submit="save"
        :width="560"
        action="确认生效"
        @close="review = undefined"
      >
        <div class="review">
          <div class="line" v-for="change in changes(review.from, review.to)" :key="change.label">
            <span>{{ change.label }}</span>
            <b>{{ change.before }} → {{ change.after }}</b>
          </div>
          <p v-if="review.to.enabled" class="note">
            约 1 分钟后首次检查，调度空闲时执行，之后每
            {{ review.to.intervalHours }} 小时检查一次。以下数据超过保留期限将被移除，无法直接撤销。
          </p>
          <div v-if="review.to.enabled" class="summary">
            <small v-for="c in activeRules(review.to)" :key="c.key">
              {{ c.label }} · {{ review.to[c.key] }} 天 ·
              {{
                c.archive && review.to.archive
                  ? '移入冷表'
                  : c.key === 'archiveCopies'
                    ? '从归档日起到期删除'
                    : '直接清理'
              }}
            </small>
          </div>
          <p class="info" v-else>保存后自动清理将关闭，保留天数仍可用于手动清理。</p>
        </div>
      </UiDialog>
      <UiDrawer v-if="history" title="清理记录" :width="540" @close="history = false">
        <small>保留最近 10 次维护结果，时间按本地时区显示。</small>
        <UiEmpty v-if="!state.runs.length" :icon="Archive" message="暂无清理记录" />
        <div v-for="(run, index) in state.runs" :key="index" class="record">
          <div class="line">
            <b>{{ run.automatic ? '自动清理' : '手动清理' }} · {{ total(run) }} 条</b>
            <span class="es-tag">
              {{
                run.paused ? '已让位' : run.hasMore ? '分批继续' : run.success ? '已完成' : '已中断'
              }}
            </span>
          </div>
          <small>
            {{ dateTime(run.startedAtUtc) }} 至 {{ dateTime(run.finishedAtUtc) }} · {{ run.actor }}
          </small>
          <div v-for="item in run.items" :key="item.category" class="line">
            <div>
              {{ categoryName(item.category) }} · {{ item.days }} 天{{
                item.archive ? ' · 已归档' : ''
              }}
              <small>{{ dateTime(item.beforeUtc) }} 之前</small>
            </div>
            <strong>{{ item.count }} 条</strong>
          </div>
        </div>
      </UiDrawer>
    </template>
  </div>
</template>
<style scoped src="./maintenance.css"></style>
