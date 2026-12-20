<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { ref, shallowRef, onMounted, defineAsyncComponent } from 'vue'
import { Plus, Pencil } from '@lucide/vue'
import { api } from '../../shared/api'
import { mergeRows } from '../../shared/liveUpdates'
import { useDashboard, useDashboardChange } from '../../shared/dashboard'
import { enumIndex, triggerKinds, type Trigger } from '../../shared/models'
import { dateTime, jobState, errorMessage } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import StatusBadge from '../../shared/components/StatusBadge.vue'
import { kinds, triggerRule } from '../triggers/rules'
import { describeCron } from '../triggers/cronDescription'
const TriggerEditor = defineAsyncComponent(() => import('../triggers/TriggerEditor.vue'))
const props = defineProps<{ jobId: string; locked?: boolean }>()
const { can, canRunNow, busy, connection } = useDashboard()
const rules = shallowRef<Trigger[]>([])
const loading = ref(true),
  error = ref('')
const editing = shallowRef<Trigger | null>()
async function reload() {
  loading.value = true
  error.value = ''
  try {
    rules.value = (await api<Trigger[]>('jobs/' + props.jobId + '/triggers')).filter(
      (t) => jobState(t.status) !== 'Deleted',
    )
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
useDashboardChange(({ triggers }) => {
  const updates = triggers.filter((t) => t.jobId === props.jobId)
  if (updates.length)
    rules.value = mergeRows(rules.value, updates).filter((t) => jobState(t.status) !== 'Deleted')
}, reload)
onMounted(reload)
</script>
<template>
  <div class="rules">
    <div class="title">
      <strong>关联触发器 · {{ rules.length }}</strong>
      <UiButton
        v-if="can('edit') && !locked"
        :disabled="busy"
        :icon="Plus"
        variant="text"
        @click="editing = null"
      >
        添加触发器
      </UiButton>
    </div>
    <UiLoading v-if="loading && !rules.length" label="正在读取调度规则" />
    <p v-else-if="error" role="alert">{{ error }}</p>
    <p v-else-if="!rules.length">还没有触发器{{ canRunNow ? '，可手动执行任务' : '' }}。</p>
    <div v-for="rule in rules" :key="rule.id" class="rule">
      <div>
        <strong>
          {{ rule.definition.name ? rule.definition.name + ' · ' : ''
          }}{{ kinds[enumIndex(rule.definition.kind, triggerKinds)] }}
        </strong>
        <p>
          {{
            rule.definition.cron ? describeCron(rule.definition.cron) : triggerRule(rule.definition)
          }}
        </p>
        <small>
          下次执行　{{ dateTime(rule.nextAtUtc) }}
          <template v-if="rule.definition.cron">· {{ rule.definition.timeZoneId }}</template>
        </small>
      </div>
      <StatusBadge :state="jobState(rule.status)" />
      <UiButton
        v-if="can('edit') && !locked"
        variant="quiet"
        label="编辑触发器"
        :icon="Pencil"
        @click="editing = rule"
      />
    </div>
    <TriggerEditor
      v-if="editing !== undefined"
      :trigger="editing ?? undefined"
      :job-id="jobId"
      @saved="connection !== 'live' && reload()"
      @close="editing = undefined"
    />
  </div>
</template>
<style scoped>
.rules {
  display: grid;
  gap: 10px;
  font-size: 13px;
}
.title,
.rule {
  display: flex;
  align-items: center;
  gap: 10px;
  justify-content: space-between;
}
.rule {
  padding: 12px 14px;
  border-radius: 10px;
  background: var(--canvas);
}
.rule > div {
  min-width: 0;
  flex: 1;
  overflow-wrap: anywhere;
}
p,
small {
  color: var(--secondary);
  line-height: 1.7;
}
small {
  font-size: 12px;
}
</style>
