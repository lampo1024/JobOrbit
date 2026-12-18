<script setup lang="ts">
import UiEmpty from '../../shared/components/UiEmpty.vue'
import { computed, ref } from 'vue'
import {
  BellRing,
  Database,
  History,
  Info,
  Layers3,
  RotateCcw,
  Save,
  SearchX,
  ShieldCheck,
  SlidersHorizontal,
  Undo2,
  Zap,
} from '@lucide/vue'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiSwitch from '../../shared/components/UiSwitch.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import SettingsDiff from './SettingsDiff.vue'
import SettingsSummary from './SettingsSummary.vue'
import SettingsHistory from './SettingsHistory.vue'
import {
  bounds,
  displayValue,
  fields,
  groups,
  type Field,
  type Group,
  type Values,
} from './settings'
import { useSettings } from './useSettings'
import { useDashboard } from '../../shared/dashboard'
const { navigate, confirmDiscard, confirmAction } = useDashboard()

const {
  busy,
  settings,
  current,
  draft,
  defaults,
  editable,
  changed,
  conflict,
  merge,
  discard,
  preview,
  compare,
  apply,
} = useSettings(() => choose('engine'))
const historyOpen = ref(false)
const group = ref<Group>('dispatch')
const icons = { dispatch: Zap, guard: ShieldCheck, alert: BellRing, engine: SlidersHorizontal }
const section = computed(() => groups.find((g) => g.id === group.value)!)
const search = ref<string | null>('')
const query = computed(() => search.value?.trim().toLowerCase() || '')
const visible = computed(() =>
  fields.filter((f) =>
    query.value
      ? (f.label + f.hint + f.key).toLowerCase().includes(query.value)
      : f.group === group.value,
  ),
)
function choose(id: Group) {
  group.value = id
  search.value = ''
}
function restore(field: Field) {
  if (!draft.value || !defaults.value) return
  Object.assign(draft.value, { [field.key]: defaults.value[field.key] })
}
function discardDraft() {
  confirmDiscard('系统配置', changed.value.length, discard)
}
function restoreGroup() {
  const affected = visible.value.filter((f) => draft.value?.[f.key] !== defaults.value?.[f.key])
  if (!affected.length) return
  confirmAction({
    title: '恢复本组默认值',
    message:
      '将把「' +
      section.value.name +
      '」中的 ' +
      affected.length +
      ' 项参数改为宿主默认值，覆盖这些参数的草稿。保存配置后才会生效。',
    action: '恢复默认值',
    standalone: true,
    submit: async () => affected.forEach(restore),
  })
}
function loadVersion(values: Values) {
  if (changed.value.length || !editable.value) return
  historyOpen.value = false
  draft.value = { ...values }
  choose(changed.value[0]?.group ?? 'dispatch')
  compare()
}
</script>
<template>
  <div class="es-page settings-page">
    <PageHeading title="系统配置">
      <template #status>
        <span v-if="settings" class="es-tag">V{{ settings.version }}</span>
      </template>
      <template v-if="settings">
        <UiButton :icon="History" @click="historyOpen = true">配置历史</UiButton>
        <template v-if="editable">
          <UiButton v-if="changed.length" :icon="Undo2" :disabled="busy" @click="discardDraft">
            撤销修改
          </UiButton>
          <UiButton
            v-else
            :icon="RotateCcw"
            :disabled="busy || !settings.overridden"
            @click="compare(true)"
          >
            恢复默认
          </UiButton>
          <UiButton
            variant="primary"
            :icon="Save"
            :disabled="busy || !changed.length || conflict"
            @click="compare()"
          >
            保存更改{{ changed.length ? ' (' + changed.length + ')' : '' }}
          </UiButton>
        </template>
        <span v-else class="es-tag">只读</span>
      </template>
    </PageHeading>
    <template v-if="settings && draft && defaults && current">
      <SettingsSummary :settings="settings" />
      <div v-if="conflict" class="banner conflict" role="alert">
        <Info :size="17" />
        <span>
          配置已更新至 V{{
            settings.version
          }}。合并将保留你修改的参数，其余采用最新值。请核对后再保存。
        </span>
        <UiButton :disabled="busy" @click="discardDraft">丢弃草稿</UiButton>
        <UiButton v-if="editable" :disabled="busy" variant="primary" @click="merge">
          合并并对比
        </UiButton>
      </div>
      <div v-else-if="!settings.policy.dispatchEnabled" class="banner" role="status">
        <Info :size="17" />
        任务派发已暂停，已受理的任务将继续排队。开启派发后会按并发与限速设置处理积压。
      </div>
      <div class="layout">
        <UiPanel class="menu">
          <div class="search">
            <UiInput v-model="search" search label="搜索参数" placeholder="搜索参数、说明" />
          </div>
          <div class="groups">
            <UiButton
              v-for="item in groups"
              :key="item.id"
              class="nav"
              variant="quiet"
              :aria-pressed="!query && group === item.id"
              @click="choose(item.id)"
            >
              <span class="nav-inner">
                <component :is="icons[item.id]" :size="17" />
                {{ item.name }}
                <i v-if="changed.some((f) => f.group === item.id)" aria-label="有未保存的修改" />
                <small>{{ fields.filter((f) => f.group === item.id).length }}</small>
              </span>
            </UiButton>
            <UiButton
              class="nav"
              variant="quiet"
              @click="navigate('maintenance', { maintenancePolicy: true })"
            >
              <span class="nav-inner">
                <Database :size="17" />
                数据维护
                <small>保留策略</small>
              </span>
            </UiButton>
          </div>
          <div class="resource">
            <strong>
              <Layers3 :size="16" />
              宿主资源
            </strong>
            <p>
              工作线程
              <b>{{ settings.maxWorkers }}</b>
            </p>
            <p>
              分组预留
              <b>{{ settings.reservedWorkers }}</b>
            </p>
            <p>
              命令队列容量
              <b>{{ settings.commandCapacity }}</b>
            </p>
          </div>
        </UiPanel>
        <UiPanel class="parameters">
          <header class="es-panel-head">
            <div>
              <h2>
                {{ query ? '搜索结果' : section.name }}
                <span class="es-count">{{ visible.length }}</span>
              </h2>
              <small>{{ query ? '在所有分组中匹配参数与说明' : section.summary }}</small>
            </div>
            <UiButton
              v-if="editable && !query"
              variant="text"
              :disabled="busy || visible.every((f) => draft?.[f.key] === defaults?.[f.key])"
              @click="restoreGroup"
            >
              本组恢复默认
            </UiButton>
          </header>
          <UiEmpty v-if="!visible.length" :icon="SearchX" message="未找到匹配的参数">
            <UiButton variant="text" @click="search = ''">清空搜索</UiButton>
          </UiEmpty>
          <div
            v-for="f in visible"
            :key="f.key"
            class="parameter"
            :class="{ modified: changed.includes(f) }"
          >
            <div class="label">
              <strong>{{ f.label }}</strong>
              <span v-if="changed.includes(f)" class="draft">待保存</span>
              <small>
                {{ f.hint }}
                <template v-if="f.kind === 'number' && f.zero">0 表示{{ f.zero }}。</template>
              </small>
            </div>
            <div class="control">
              <span v-if="!editable" class="read-value">{{ displayValue(f, current) }}</span>
              <template v-else-if="f.kind === 'switch'">
                <span class="switch-value" :class="{ enabled: draft[f.key] }">
                  {{ draft[f.key] ? '已开启' : '已关闭' }}
                </span>
                <UiSwitch v-model="draft[f.key]" :label="f.label" :disabled="busy" />
              </template>
              <template v-else>
                <div class="numeric">
                  <UiNumber
                    v-model="draft[f.key]"
                    :label="f.label"
                    v-bind="bounds(f, settings)"
                    :disabled="busy"
                  />
                </div>
                <span class="unit">{{ f.unit }}</span>
              </template>
            </div>
            <div class="baseline">
              <small>默认 {{ displayValue(f, defaults) }}</small>
              <UiButton
                v-if="editable"
                :label="'恢复默认 · ' + f.label"
                variant="text"
                :icon="RotateCcw"
                :disabled="busy || draft[f.key] === defaults[f.key]"
                @click="restore(f)"
              />
            </div>
          </div>
          <footer>
            <Database :size="15" />
            <span v-if="!settings.canPersist">当前存储不支持保存系统配置。</span>
            <span v-else-if="!editable">当前账号仅可查看配置。</span>
            <span v-else-if="settings.inMemory">
              内存模式，保存后立即生效，重启后恢复宿主默认值。
            </span>
            <span v-else>保存后立即生效，配置与版本历史随调度数据持久化。</span>
          </footer>
        </UiPanel>
      </div>
      <SettingsHistory
        v-if="historyOpen"
        :settings="settings"
        :current="current"
        :editable="editable"
        :dirty="!!changed.length"
        @load="loadVersion"
        @close="historyOpen = false"
      />
      <UiDialog
        v-if="preview"
        :title="preview.reset ? '恢复宿主默认值' : '确认配置变更'"
        :action="preview.reset ? '确认恢复' : '确认生效'"
        :width="580"
        :submit="apply"
        @close="preview = undefined"
      >
        <p class="description">
          {{
            preview.reset
              ? '移除所有运行覆盖，后续启动时跟随宿主配置。'
              : '以下变更将立即应用至整个调度实例。'
          }}
          当前版本 V{{ preview.version }}
        </p>
        <SettingsDiff :from="preview.from" :to="preview.to" />
        <p v-if="preview.from.dispatchEnabled && !preview.to.dispatchEnabled" class="banner">
          暂停派发后，新到期的任务会继续排队。请关注积压和未完成执行上限。
        </p>
        <p v-if="!preview.from.dispatchEnabled && preview.to.dispatchEnabled" class="banner">
          恢复派发后，排队任务会开始执行。请先确认并发与限速设置。
        </p>
        <p
          v-if="preview.from.notificationsEnabled && !preview.to.notificationsEnabled"
          class="banner"
        >
          新告警将只保留站内记录，不再发送至外部渠道。
        </p>
        <p
          v-if="!preview.applied && (conflict || preview.version !== settings.version)"
          class="banner"
          role="alert"
        >
          其他管理员已更新配置，请关闭窗口并载入最新版本。
        </p>
      </UiDialog>
    </template>
  </div>
</template>
<style scoped src="./settings.css"></style>
