<script setup lang="ts">
import { computed, onDeactivated, shallowRef } from 'vue'
import { Download, Eye, Monitor, Smartphone, Tablet, Terminal, Globe } from '@lucide/vue'
import { usePage } from '../../shared/dashboard'
import { dateTime } from '../../shared/display'
import { downloadJson } from '../../shared/download'
import { useFilterSearch } from '../../shared/useFilterSearch'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDateRange from '../../shared/components/UiDateRange.vue'
import UiDrawer from '../../shared/components/UiDrawer.vue'
import UiTable from '../../shared/components/UiTable.vue'
import UiTablePanel from '../../shared/components/UiTablePanel.vue'
import AuditInputs from './AuditInputs.vue'
import { auditLimit, type AuditEntry } from './audit'
import { useAuditRecords } from './useAuditRecords'

const { actor, action, target, dates, rows, error, clear, load, applied, query } = useAuditRecords()
const { busy, can, refreshTable, showNotice } = usePage(load)
const { schedule, search } = useFilterSearch(busy, () => {
  if (!query.value.invalid) void refreshTable(true)
})
const detail = shallowRef<AuditEntry>()
onDeactivated(() => {
  detail.value = undefined
})
const columns = [
  { key: 'at', label: '操作时间', width: 166 },
  { key: 'actor', label: '操作人', minWidth: 110 },
  { key: 'action', label: '操作名称', minWidth: 144 },
  { key: 'result', label: '结果', width: 112 },
  { key: 'ip', label: '操作 IP', minWidth: 136 },
  { key: 'client', label: '浏览器 / 设备', minWidth: 162 },
  { key: 'target', label: '对象 ID', minWidth: 104 },
  { key: 'reason', label: '说明', minWidth: 130 },
  { key: 'details', label: '详情', width: 64, fixed: 'right' as const },
]
const devices: Record<string, typeof Monitor> = {
  电脑: Monitor,
  手机: Smartphone,
  平板: Tablet,
  接口客户端: Terminal,
}
// 正在输入或查询失败时，不能把旧结果导出为新条件下的数据。
const exportable = computed(
  () =>
    !busy.value && !error.value && rows.value.length > 0 && applied.value?.key === query.value.key,
)
function exportRows() {
  if (!can('export') || !exportable.value) return
  downloadJson(
    'joborbit-audit.json',
    rows.value.map(({ id, atUtc, actor, action, target, success, reason, version, client }) => ({
      id,
      atUtc,
      actor,
      action,
      target,
      success,
      reason,
      version,
      client: client ?? null,
    })),
  )
  showNotice('已导出 ' + rows.value.length + ' 条审计记录')
}
function reset() {
  clear()
  search()
}
function byActor(name: string) {
  actor.value = name
  search()
}
function byTarget(id: string) {
  target.value = id
  search()
}
</script>
<template>
  <div class="es-page es-fill-page">
    <PageHeading title="操作审计">
      <template #status>
        <span class="limit">最近 {{ auditLimit }} 条匹配记录</span>
      </template>
      <UiButton v-if="can('export')" :icon="Download" :disabled="!exportable" @click="exportRows">
        导出记录
      </UiButton>
    </PageHeading>
    <UiTablePanel
      title="审计记录"
      :count="rows.length"
      layout="tags"
      fill
      collapse-on-mobile
      :invalid="!!query.invalid"
      @reset="reset"
    >
      <template #filters>
        <AuditInputs
          v-model:actor="actor"
          v-model:action="action"
          v-model:target="target"
          @schedule="schedule"
          @search="search"
        />
        <UiDateRange
          v-model="dates"
          label="操作日期"
          placeholder="操作日期范围"
          @update:model-value="search"
        />
      </template>
      <template #extraFilters>
        <span v-if="error" class="validation" role="alert">{{ error }}</span>
      </template>
      <UiTable
        :columns="columns"
        :rows="rows"
        :filter-search="applied?.key"
        :selected="detail?.id"
        :min-width="1128"
        paginate
        empty="暂无匹配的审计记录"
        @select="detail = $event"
      >
        <template #at="{ row }">
          <span class="at">{{ dateTime(row.atUtc) }}</span>
        </template>
        <template #actor="{ row }">
          <UiButton
            variant="text"
            :label="'按操作人筛选 · ' + row.actor"
            @click.stop="byActor(row.actor)"
          >
            <bdi class="actor">{{ row.actor }}</bdi>
          </UiButton>
        </template>
        <template #action="{ row }">
          <strong class="action">{{ row.action }}</strong>
          <span v-if="row.version != null" class="version">v{{ row.version }}</span>
        </template>
        <template #target="{ row }">
          <UiButton
            v-if="row.target"
            variant="quiet"
            :label="'按对象筛选 · ' + row.target"
            @click.stop="byTarget(row.target)"
          >
            <code>{{ row.target.slice(0, 8) }}</code>
          </UiButton>
          <span v-else class="muted">—</span>
        </template>
        <template #result="{ row }">
          <span class="es-badge" :class="row.success ? 'es-badge--Succeeded' : 'es-badge--Failed'">
            {{ row.success ? '成功' : '拒绝或失败' }}
          </span>
        </template>
        <template #ip="{ row }">
          <span v-if="row.client?.ip" class="address" :data-es-tooltip="row.client.ip">
            {{ row.client.ip }}
          </span>
          <span v-else class="muted">—</span>
        </template>
        <template #client="{ row }">
          <div v-if="row.client" class="client">
            <component :is="devices[row.client.device] ?? Globe" :size="16" aria-hidden="true" />
            <div>
              {{ row.client.browser }}
              <small>{{ row.client.operatingSystem }} · {{ row.client.device }}</small>
            </div>
          </div>
          <span v-else class="muted">—</span>
        </template>
        <template #reason="{ row }">
          <span class="reason" :data-es-tooltip="row.reason || undefined">
            {{ row.reason || '—' }}
          </span>
        </template>
        <template #details="{ row }">
          <UiButton :icon="Eye" variant="quiet" label="查看审计详情" @click.stop="detail = row" />
        </template>
      </UiTable>
    </UiTablePanel>
    <UiDrawer v-if="detail" title="审计详情" :width="530" @close="detail = undefined">
      <div class="summary">
        <strong>{{ detail.action }}</strong>
        <span class="es-badge" :class="detail.success ? 'es-badge--Succeeded' : 'es-badge--Failed'">
          {{ detail.success ? '成功' : '拒绝或失败' }}
        </span>
      </div>
      <dl class="facts">
        <dt>操作人</dt>
        <dd>
          <bdi>{{ detail.actor }}</bdi>
        </dd>
        <dt>操作时间</dt>
        <dd>{{ dateTime(detail.atUtc) }}</dd>
        <template v-if="detail.client">
          <dt>操作 IP</dt>
          <dd>{{ detail.client.ip || '未获取' }}</dd>
          <dt>浏览器</dt>
          <dd>{{ detail.client.browser }}</dd>
          <dt>设备</dt>
          <dd>{{ detail.client.device }} · {{ detail.client.operatingSystem }}</dd>
        </template>
        <template v-else>
          <dt>客户端</dt>
          <dd class="muted">未记录</dd>
        </template>
        <dt>{{ detail.operation ? '批次号' : '对象 ID' }}</dt>
        <dd>{{ detail.target || '—' }}</dd>
        <template v-if="detail.version != null">
          <dt>对象版本</dt>
          <dd>v{{ detail.version }}</dd>
        </template>
        <dt>记录 ID</dt>
        <dd>{{ detail.id }}</dd>
        <dt>说明</dt>
        <dd>{{ detail.reason || '—' }}</dd>
      </dl>
    </UiDrawer>
  </div>
</template>
<style scoped>
.limit,
.muted,
.reason,
.version,
.facts dt {
  color: var(--muted);
}
.limit,
.version {
  font-size: 12px;
}
.version {
  margin-left: 8px;
}
.at {
  font-variant-numeric: tabular-nums;
}
.address {
  display: block;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  font-variant-numeric: tabular-nums;
}
.client {
  display: flex;
  align-items: center;
  gap: 9px;
  line-height: 1.5;
}
.client svg {
  flex: none;
  color: var(--muted);
}
.client small {
  display: block;
  color: var(--muted);
  font-size: 12px;
}
.action {
  font-weight: 550;
  color: var(--text);
}
.actor {
  display: block;
  max-width: 12ch;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
.reason {
  display: -webkit-box;
  -webkit-line-clamp: 2;
  -webkit-box-orient: vertical;
  overflow: hidden;
  white-space: normal;
  overflow-wrap: anywhere;
  line-height: 1.55;
}
.summary {
  display: flex;
  gap: 12px;
  align-items: center;
  justify-content: space-between;
  font-size: 17px;
  color: var(--text);
  border-bottom: 1px solid var(--line);
  padding-bottom: 18px;
}
.facts {
  display: grid;
  grid-template-columns: 72px minmax(0, 1fr);
  gap: 16px;
  margin: 20px 0;
  line-height: 1.6;
}
.facts dd {
  margin: 0;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
  font-variant-numeric: tabular-nums;
}
.validation {
  grid-column: 1/-1;
  color: var(--danger);
  font-size: 13px;
}
@media (max-width: 560px) {
  .limit {
    display: none;
  }
}
</style>
