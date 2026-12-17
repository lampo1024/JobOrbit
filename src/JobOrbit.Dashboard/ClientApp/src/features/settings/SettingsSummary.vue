<script setup lang="ts">
import { Activity, BellRing, Cpu, ListTodo } from '@lucide/vue'
import { useDashboard } from '../../shared/dashboard'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import type { RuntimeSettings } from './settings'

defineProps<{ settings: RuntimeSettings }>()
const { snapshot } = useDashboard()
</script>
<template>
  <div class="metrics">
    <UiPanel>
      <span class="tile" :class="{ off: !settings.policy.dispatchEnabled }">
        <Activity :size="21" />
      </span>
      <div>
        <small>任务派发</small>
        <strong>{{ settings.policy.dispatchEnabled ? '正常派发' : '已暂停' }}</strong>
      </div>
    </UiPanel>
    <UiPanel>
      <span class="tile"><Cpu :size="21" /></span>
      <div>
        <small>运行中 / 并发上限</small>
        <strong>
          <UiAnimatedNumber :value="snapshot?.running ?? 0" />
          <span>/ {{ settings.policy.concurrencyLimit }}</span>
        </strong>
      </div>
    </UiPanel>
    <UiPanel>
      <span class="tile"><ListTodo :size="21" /></span>
      <div>
        <small>等待派发</small>
        <strong>
          <UiAnimatedNumber :value="snapshot?.pending ?? 0" />
          <span>条</span>
        </strong>
      </div>
    </UiPanel>
    <UiPanel>
      <span class="tile" :class="{ off: !settings.policy.notificationsEnabled }">
        <BellRing :size="21" />
      </span>
      <div>
        <small>告警外发</small>
        <strong>{{ settings.policy.notificationsEnabled ? '已允许' : '已静默' }}</strong>
      </div>
    </UiPanel>
  </div>
</template>
<style scoped>
.metrics {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 14px;
}
.es-panel {
  display: flex;
  align-items: center;
  padding: 16px var(--pad);
  gap: 14px;
}
.tile {
  display: grid;
  place-items: center;
  flex: none;
  width: 44px;
  height: 44px;
  border-radius: 13px;
  background: var(--success-soft);
  color: var(--green);
}
.es-panel:nth-child(2) .tile {
  background: var(--tint);
  color: var(--primary);
}
.es-panel:nth-child(3) .tile {
  background: var(--violet-soft);
  color: var(--violet);
}
.es-panel:nth-child(4) .tile {
  background: var(--cyan-soft);
  color: var(--cyan);
}
.metrics .es-panel .off {
  color: var(--warning);
  background: var(--warning-soft);
}
small {
  color: var(--secondary);
  font-size: 12px;
}
strong {
  display: block;
  font-size: 19px;
  font-weight: 640;
  line-height: 1.4;
  margin-top: 3px;
}
strong > span:last-child {
  font-size: 14px;
  font-weight: 500;
  color: var(--secondary);
}
@media (max-width: 1150px) {
  .metrics {
    gap: 9px;
  }
  .es-panel {
    padding: 14px;
    gap: 10px;
  }
  .tile {
    width: 36px;
    height: 36px;
  }
}
@media (max-width: 880px) {
  .metrics {
    grid-template-columns: 1fr 1fr;
  }
  .es-panel {
    padding: 10px 12px;
  }
  strong {
    font-size: 16px;
  }
}
@media (max-width: 410px) {
  .tile {
    display: none;
  }
}
</style>
