<script setup lang="ts">
import { computed, useId } from 'vue'
import { ArrowUpRight, Cpu, MemoryStick, Network, Server, Workflow } from '@lucide/vue'
import { useDashboard } from '../../shared/dashboard'
import { clock } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiMetricGrid from '../../shared/components/UiMetricGrid.vue'
import { memorySize, trace, uptime } from './hostResources'

defineProps<{
  compact?: boolean
  node?: { name?: string; local: boolean; waiting: number; unavailable: number }
}>()
const { hostResources, connection, navigate } = useDashboard()
const current = computed(() => hostResources.value.at(-1))
const id = useId()
const stamp = computed(() => {
  if (connection.value === 'retrying') return '正在重连'
  if (!current.value) return connection.value === 'connecting' ? '连接中' : '暂无采样'
  return clock(new Date(current.value.atUtc)) + ' 采样'
})
const cards = computed(() => {
  const s = current.value
  const cpu = s?.cpuPercent
  const peak = Math.max(...hostResources.value.map((row) => row.cpuPercent ?? 0))
  const [size, unit] = memorySize(s?.workingSetBytes)
  const cards = [
    {
      key: 'cpuPercent',
      label: '进程 CPU',
      icon: Cpu,
      color: 'var(--primary)',
      value:
        cpu != null
          ? cpu.toFixed(1)
          : s && hostResources.value.length === 1 && connection.value === 'live'
            ? '采样中'
            : '—',
      unit: cpu != null ? '%' : '',
      detail: s
        ? s.processors + ' 个逻辑核' + (cpu != null ? ' · 峰值 ' + peak.toFixed(1) + '%' : '')
        : '',
      tip: '当前宿主进程占 .NET 可用 CPU 的比例，峰值取最近两分钟内的有效样本。',
    },
    {
      key: 'workingSetBytes',
      label: '驻留内存',
      icon: MemoryStick,
      color: 'var(--cyan)',
      value: size,
      unit,
      detail: s ? '托管内存 ' + memorySize(s.managedBytes).join(' ') : '',
      tip:
        '宿主进程实际驻留的物理内存。托管内存为运行时估算值。' +
        (s ? '第 2 代 GC 累计 ' + s.gen2Collections + ' 次。' : ''),
    },
    {
      key: 'threads',
      label: '.NET 线程池',
      icon: Workflow,
      color: 'var(--violet)',
      value: s?.threads ?? '—',
      unit: s ? '线程' : '',
      detail: s ? '工作中 ' + s.busyThreads + ' · 排队 ' + s.queuedItems : '',
      tip: '当前宿主进程的线程池线程数、忙碌工作线程数和排队工作项。调度任务的等待队列单独统计。',
    },
  ] as const
  return cards.map((card) => {
    const points = trace(hostResources.value, card.key)
    return {
      ...card,
      gradient: id + '-' + card.key,
      last: points.at(-1),
      line: points.map((p) => p.x + ',' + p.y).join(' '),
      first: points[0],
    }
  })
})
</script>

<template>
  <UiMetricGrid class="resources" :class="{ compact }" aria-label="宿主进程与节点监控">
    <article class="identity">
      <template v-if="node">
        <span class="caption">
          <Network :size="15" />
          {{ node.local ? '本地节点' : '主节点' }}
        </span>
        <strong class="name" :data-es-tooltip="node.name">{{ node.name || '未检测到' }}</strong>
        <div class="detail" v-if="!node.local">
          等待接管 {{ node.waiting }}
          <span :class="{ alert: node.unavailable }">超时或离线 {{ node.unavailable }}</span>
        </div>
        <div class="detail" v-else>已运行 {{ uptime(current?.uptimeSeconds) }}</div>
      </template>
      <template v-else>
        <span class="caption">
          <Server :size="15" />
          宿主进程
        </span>
        <UiButton variant="text" @click="navigate('nodes')">
          资源监控
          <ArrowUpRight :size="14" />
        </UiButton>
        <div class="detail">
          {{ connection === 'live' && current ? '已运行 ' + uptime(current.uptimeSeconds) : stamp }}
        </div>
      </template>
    </article>
    <article
      v-for="card in cards"
      :key="card.key"
      :style="{ '--accent': card.color }"
      :data-es-tooltip="card.tip"
      tabindex="0"
    >
      <span class="caption">
        <component :is="card.icon" :size="15" />
        {{ card.label }}
      </span>
      <div class="reading">
        <strong :class="{ pending: card.value === '采样中' }">
          {{ card.value }}
          <small v-if="card.unit">{{ card.unit }}</small>
        </strong>
        <svg v-if="card.last" aria-hidden="true" viewBox="0 0 120 40" fill="none">
          <defs>
            <linearGradient :id="card.gradient" x1="0" y1="0" x2="0" y2="1">
              <stop stop-color="currentColor" stop-opacity=".21" />
              <stop offset="1" stop-color="currentColor" stop-opacity="0" />
            </linearGradient>
          </defs>
          <path d="M3 36H117" stroke="var(--line)" stroke-dasharray="3 3" />
          <polygon
            :points="card.first.x + ',39 ' + card.line + ' 117,39'"
            :fill="'url(#' + card.gradient + ')'"
          />
          <polyline
            :points="card.line"
            stroke="currentColor"
            stroke-linejoin="round"
            stroke-width="1.6"
            vector-effect="non-scaling-stroke"
          />
          <circle :cx="card.last.x" :cy="card.last.y" r="3" fill="currentColor" />
        </svg>
      </div>
      <div class="detail">{{ card.detail || '暂无指标' }}</div>
    </article>
  </UiMetricGrid>
  <div v-if="node" class="monitor-info">
    <span>
      当前宿主进程
      <span v-if="!node.local">· 已运行 {{ uptime(current?.uptimeSeconds) }}</span>
    </span>
    <span>
      {{ stamp }}
      <template v-if="connection === 'live' && current">· 每 5 秒更新 · 近 2 分钟</template>
    </span>
  </div>
</template>

<style scoped>
.resources,
.monitor-info {
  font-variant-numeric: tabular-nums;
}
article {
  min-width: 0;
  background: var(--surface);
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 7px;
  align-content: center;
  padding: 16px var(--pad);
}
article:focus-visible {
  outline: 2px solid var(--primary);
  outline-offset: -3px;
}
.caption,
.reading,
.monitor-info,
.detail {
  display: flex;
  align-items: center;
  gap: 8px;
}
.caption {
  font-size: 13px;
  color: var(--secondary);
  font-weight: 500;
}
.caption svg {
  color: var(--accent, var(--muted));
}
.reading,
.monitor-info {
  justify-content: space-between;
}
.reading {
  height: 34px;
}
.reading strong {
  font-size: 26px;
  letter-spacing: -0.025em;
  white-space: nowrap;
  font-weight: 600;
}
.reading small {
  color: var(--secondary);
  font-size: 13px;
  letter-spacing: 0;
  font-weight: 500;
  margin-left: 5px;
}
.reading svg {
  color: var(--accent);
  width: 42%;
  min-width: 0;
  max-height: 40px;
  margin-top: -8px;
}
.reading strong.pending {
  font-size: 16px;
  color: var(--muted);
}
.name {
  font-size: 18px;
  line-height: 34px;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.detail,
.monitor-info {
  font-size: 12px;
  color: var(--muted);
  line-height: 18px;
}
.detail {
  gap: 12px;
  white-space: nowrap;
}
.alert {
  color: var(--danger);
}
.monitor-info {
  margin-top: calc(6px - var(--gap));
  padding: 0 3px;
  flex-wrap: wrap;
  gap: 2px 12px;
}
.identity .es-button {
  justify-self: start;
  margin-left: -5px;
}
.compact article {
  padding-block: 12px;
  gap: 3px;
}
.compact .reading strong {
  font-size: 21px;
}
@container metrics (max-width: 950px) {
  article {
    padding-inline: 12px;
  }
  .detail {
    gap: 6px;
  }
}
@media (max-width: 1100px), (max-height: 760px) {
  article {
    padding: 9px 12px;
    gap: 3px;
  }
  .reading,
  .name {
    height: 27px;
    line-height: 27px;
  }
  .name {
    font-size: 15px;
  }
  .reading strong {
    font-size: 21px;
  }
}
@container metrics (max-width: 740px) {
  article {
    padding: 8px 10px;
    gap: 2px;
  }
  .detail {
    font-size: 11px;
    flex-wrap: wrap;
    gap: 0 5px;
    line-height: 16px;
  }
  .reading strong,
  .compact .reading strong {
    font-size: 18px;
  }
  .reading small {
    font-size: 11px;
    margin-left: 3px;
  }
  .caption {
    font-size: 12px;
    gap: 4px;
  }
}
@container metrics (min-width: 530px) and (max-width: 680px) {
  .reading svg {
    display: none;
  }
}
@media (max-height: 570px) {
  .resources:not(.compact) .detail,
  .monitor-info {
    display: none;
  }
  article {
    padding-block: 6px;
  }
}
</style>
