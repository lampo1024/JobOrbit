<script setup lang="ts">
import { computed } from 'vue'
import {
  SquareTerminal,
  ChevronRight,
  CircleCheck,
  CircleAlert,
  CirclePlay,
  CloudOff,
} from '@lucide/vue'
import { useDashboard } from '../../shared/dashboard'
import { dateTime } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import { executionMessage, connectionState } from './executionLog'

const { connection, executionLog, navigate, page } = useDashboard()
const entry = computed(() => executionLog.value.entries.at(-1))
const message = computed(() => (entry.value ? executionMessage(entry.value) : '等待任务开始执行…'))
const statusIcon = computed(() => {
  switch (entry.value?.phase) {
    case 'Succeeded':
      return CircleCheck
    case 'Started':
    case 'Running':
      return CirclePlay
    default:
      return CircleAlert
  }
})
</script>

<template>
  <footer class="execution-bar" aria-label="最新执行事件">
    <span class="caption">
      <SquareTerminal :size="16" />
      <span>实时日志</span>
    </span>
    <div v-if="connection !== 'live'" class="offline" role="status">
      <CloudOff :size="15" />
      {{ connectionState[connection] }}
    </div>
    <div
      v-else-if="entry"
      class="latest"
      :key="entry.executionId + entry.attempt + entry.phase"
      :data-es-tooltip="dateTime(entry.atUtc) + ' · ' + message + ' · 第 ' + entry.attempt + ' 次'"
    >
      <time :datetime="entry.atUtc">[{{ dateTime(entry.atUtc).slice(11) }}]</time>
      <component :is="statusIcon" :size="14" :class="entry.phase" />
      <span>{{ message }}</span>
    </div>
    <div v-else class="latest">{{ message }}</div>
    <UiButton
      v-if="page !== 'live-log'"
      variant="text"
      class="open-log"
      label="查看全部实时执行日志"
      @click="navigate('live-log')"
    >
      <span>查看全部</span>
      <ChevronRight :size="14" />
    </UiButton>
    <span v-else class="capacity">最近 {{ executionLog.capacity || '—' }} 条</span>
  </footer>
</template>
<style scoped>
.execution-bar,
.caption,
.latest,
.offline {
  display: flex;
  align-items: center;
  gap: 7px;
  min-width: 0;
}
.execution-bar {
  flex: none;
  border-top: 1px solid var(--line);
  height: var(--status-bar-height);
  padding: 0 clamp(14px, 2.1vw, 32px);
  background: var(--surface);
  font-size: 12px;
  color: var(--secondary);
  gap: 14px;
}
.caption {
  flex: none;
  color: var(--primary);
  font-weight: 600;
  padding-right: 14px;
  border-right: 1px solid var(--line);
}
.latest,
.offline {
  flex: 1;
}
.latest span {
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}
time {
  font:
    12px Consolas,
    monospace;
  color: var(--muted);
}
.latest svg,
.offline {
  color: var(--danger);
}
.latest .Succeeded {
  color: var(--green);
}
.latest .Running,
.latest .Started {
  color: var(--primary);
}
.latest .Cancelled {
  color: var(--muted);
}
.execution-bar .open-log,
.capacity {
  flex: none;
  font-size: 12px;
}
@media (prefers-reduced-motion: no-preference) {
  .latest {
    animation: log-enter 0.18s ease-out;
  }
  @keyframes log-enter {
    from {
      opacity: 0.6;
      transform: translateY(3px);
    }
  }
}
@media (max-width: 640px) {
  .caption span,
  .open-log span,
  .capacity {
    display: none;
  }
  .execution-bar {
    gap: 8px;
  }
  .caption {
    border: 0;
    padding: 0;
  }
  .latest {
    gap: 5px;
  }
  .execution-bar .open-log {
    width: 30px;
    padding: 0;
  }
}
</style>
