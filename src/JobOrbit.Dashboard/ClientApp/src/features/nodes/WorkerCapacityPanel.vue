<script setup lang="ts">
import { computed } from 'vue'
import { ArrowUpRight } from '@lucide/vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiPanel from '../../shared/components/UiPanel.vue'
import { useDashboard } from '../../shared/dashboard'
import type { Snapshot } from '../../shared/models'
import type { SchedulerHealth } from '../../shared/liveUpdates'
import { percentage, workerSlots, type WorkerCapacity } from './capacity'
import { uptime } from './hostResources'

const props = defineProps<{
  capacity: WorkerCapacity
  snapshot: Snapshot
  health: SchedulerHealth
}>()
const { navigate } = useDashboard()
const slots = computed(() =>
  workerSlots(props.capacity, props.snapshot.maxWorkers, props.snapshot.running),
)
const occupied = computed(() => percentage(props.snapshot.running, props.snapshot.maxWorkers))
const reserved = computed(() => percentage(props.capacity.reservedInUse, props.snapshot.maxWorkers))
const queues = computed(
  () =>
    [
      {
        label: '就绪排队',
        value: props.snapshot.pending,
        status: 'Pending',
        warn:
          props.capacity.queueThreshold > 0 &&
          props.snapshot.pending >= props.capacity.queueThreshold,
      },
      {
        label: '等待重试',
        value: props.snapshot.retryWaiting,
        status: 'RetryWaiting',
        warn: false,
      },
      { label: '延迟预约', value: props.snapshot.delayed ?? 0, status: 'Delayed', warn: false },
    ] as const,
)
const bars = computed(() => {
  const { health: h, capacity: c, snapshot: s } = props
  return [
    {
      label: '未完成任务',
      count: s.pending + s.running + s.retryWaiting + (s.delayed ?? 0),
      limit: h.pendingLimit,
      tip: '包括就绪、执行中、等待重试和延迟预约。关键组的即时任务可使用最后的预留名额。',
    },
    {
      label: '延迟预约',
      count: s.delayed ?? 0,
      limit: h.reservationLimit,
      tip: '未到期的预约占用未完成容量，到期前不占工作线程。',
    },
    {
      label: '命令队列',
      count: h.commandDepth,
      limit: c.commandCapacity,
      tip: '等待调度引擎处理的内部命令，包含读取、写入和完成回执。',
    },
  ]
})
</script>
<template>
  <div class="capacity-grid">
    <UiPanel title="工作线程与并发" class="worker-panel">
      <template #tools>
        <span class="supplement" :class="{ warn: !snapshot.dispatchEnabled || slots.excess }">
          {{
            !snapshot.dispatchEnabled
              ? '已暂停派发'
              : slots.excess
                ? '并发下调中'
                : capacity.dispatchesPerSecond
                  ? '每秒最多派发 ' + capacity.dispatchesPerSecond + ' 次'
                  : '派发不限速'
          }}
        </span>
      </template>
      <div class="worker-body">
        <div
          class="dial"
          role="img"
          :aria-label="'执行中 ' + snapshot.running + '，并发上限 ' + snapshot.maxWorkers"
        >
          <svg viewBox="0 0 120 120" fill="none" aria-hidden="true">
            <circle cx="60" cy="60" r="53" stroke="var(--track)" />
            <circle
              cx="60"
              cy="60"
              r="53"
              pathLength="100"
              stroke="var(--primary)"
              :stroke-dasharray="occupied + ' 100'"
            />
            <circle
              cx="60"
              cy="60"
              r="53"
              pathLength="100"
              stroke="var(--violet)"
              :stroke-dasharray="reserved + ' 100'"
            />
          </svg>
          <strong :class="{ warn: slots.excess }">
            {{ Math.round(occupied) }}
            <small>%</small>
          </strong>
          <span>并发占用</span>
        </div>
        <div class="allocation">
          <div
            class="limit"
            data-es-tooltip="调度工作线程是异步工作循环。系统配置中的并发上限决定可同时执行的数量。"
          >
            <span>
              工作线程
              <b>{{ capacity.maxWorkers }}</b>
            </span>
            <span>
              并发上限
              <b>{{ snapshot.maxWorkers }}</b>
            </span>
          </div>
          <div class="pair" data-es-tooltip="其他分组可以使用的共享并发名额。">
            <span>共享并发</span>
            <strong>
              {{ slots.sharedUsed }}
              <small>/ {{ slots.shared }}</small>
            </strong>
          </div>
          <div
            class="pair dedicated"
            data-es-tooltip="先占用本组专属名额，超过预留后才使用共享并发。"
          >
            <span>分组预留</span>
            <strong>
              {{ capacity.reservedInUse }}
              <small>/ {{ capacity.reservedWorkers }}</small>
            </strong>
          </div>
        </div>
      </div>
      <div class="panel-foot">
        <UiButton variant="text" @click="navigate('active', { status: 'Running' })">
          执行中 {{ snapshot.running }}
          <ArrowUpRight :size="14" />
        </UiButton>
        <span v-if="slots.excess" class="warn">超出上限 {{ slots.excess }}，等待在途任务结束</span>
        <span v-else>
          共享空闲 {{ slots.available }} · 专属空闲
          {{ capacity.reservedWorkers - capacity.reservedInUse }}
          <template v-if="slots.inactive">· 未启用 {{ slots.inactive }}</template>
        </span>
      </div>
    </UiPanel>
    <UiPanel title="排队与容量" class="queue-panel">
      <template #tools>
        <span class="supplement">最久等待 {{ uptime(health.oldestWaitSeconds) }}</span>
      </template>
      <div class="queue-strip">
        <div class="queue-tile" v-for="item in queues" :key="item.status">
          <span>
            {{ item.label }}
            <ArrowUpRight :size="13" />
          </span>
          <strong :class="{ warn: item.warn }">{{ item.value }}</strong>
          <UiButton
            variant="quiet"
            class="open"
            :label="'查看' + item.label + '记录'"
            @click="navigate('active', { status: item.status })"
          />
        </div>
      </div>
      <div class="meters">
        <div
          class="bar"
          v-for="row in bars"
          :key="row.label"
          :data-es-tooltip="row.tip"
          tabindex="0"
        >
          <span>{{ row.label }}</span>
          <div class="track" :class="{ unlimited: !row.limit }">
            <i
              v-if="row.limit"
              :class="{ full: row.count >= row.limit }"
              :style="{ width: percentage(row.count, row.limit) + '%' }"
            />
          </div>
          <span>
            <b>{{ row.count }}</b>
            / {{ row.limit || '不限' }}
          </span>
        </div>
      </div>
      <div class="panel-foot">
        <span>
          关键组接单预留
          <b>{{ health.reservedPending }}</b>
        </span>
        <span>
          累计拒绝
          <b :class="{ warn: health.rejected }">{{ health.rejected }}</b>
        </span>
      </div>
    </UiPanel>
  </div>
</template>
<style scoped>
.capacity-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--gap);
  font-variant-numeric: tabular-nums;
}
.capacity-grid > section {
  display: flex;
  flex-direction: column;
  container: cap / inline-size;
  --entry-order: 2;
}
.supplement,
.panel-foot,
small,
.dial span,
.queue-tile span,
.bar {
  font-size: 12px;
  color: var(--muted);
  font-weight: 400;
}
.worker-body,
.panel-foot,
.limit,
.pair,
.queue-tile span {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}
.worker-body {
  padding: 4px var(--pad) 16px;
  flex: 1;
  gap: clamp(12px, 6cqi, 54px);
}
.dial {
  position: relative;
  display: grid;
  align-content: center;
  justify-items: center;
  flex: none;
  width: clamp(102px, 28cqi, 142px);
  aspect-ratio: 1;
  gap: 3px;
}
.dial svg {
  position: absolute;
  width: 100%;
  inset: 0;
  transform: rotate(-90deg);
  stroke-width: 9px;
}
.dial strong {
  font-size: clamp(22px, 6cqi, 32px);
  line-height: 1.1;
  letter-spacing: -0.03em;
}
.dial small {
  font-size: 15px;
  margin-left: 2px;
}
.allocation {
  flex: 1;
  min-width: 0;
  font-size: 13px;
}
.limit {
  border-bottom: 1px solid var(--line);
  padding-bottom: 12px;
  margin-bottom: 12px;
  color: var(--secondary);
}
.limit b {
  margin-left: 5px;
  font-size: 16px;
}
.pair {
  margin-top: 10px;
  color: var(--secondary);
}
.pair span:before {
  content: '';
  display: inline-block;
  width: 8px;
  height: 8px;
  border-radius: 2px;
  background: var(--primary);
  margin-right: 8px;
}
.dedicated span:before {
  background: var(--violet);
}
.pair strong,
b {
  color: var(--text);
  font-weight: 600;
}
.pair strong {
  font-size: 16px;
}
.panel-foot {
  min-height: 44px;
  border-top: 1px solid var(--line);
  padding: 3px var(--pad);
  flex-wrap: wrap;
  gap: 2px 8px;
}
.panel-foot .es-button {
  margin-left: -6px;
}
.queue-strip {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  margin: 0 var(--pad);
}
.queue-tile {
  position: relative;
  padding: 0 12px;
  border-left: 1px solid var(--line);
}
.queue-tile:first-child {
  padding-left: 0;
  border-left: 0;
}
.queue-tile span {
  justify-content: flex-start;
  gap: 3px;
}
.queue-tile strong {
  display: block;
  font-size: 22px;
  font-weight: 600;
  margin-top: 3px;
}
.queue-tile:hover strong,
.queue-tile:focus-within strong {
  color: var(--primary);
}
.queue-tile .open.es-button {
  position: absolute;
  inset: 0;
  height: 100%;
  width: 100%;
  background: transparent;
}
.meters {
  display: grid;
  flex: 1;
  align-content: center;
  gap: 8px;
  padding: 15px var(--pad);
}
.bar {
  display: grid;
  grid-template-columns: 76px 1fr 100px;
  align-items: center;
  gap: 8px;
}
.bar span:last-child {
  text-align: right;
}
.track {
  height: 6px;
  border-radius: 6px;
  background: var(--track);
  overflow: hidden;
}
.unlimited {
  background: repeating-linear-gradient(120deg, var(--track) 0 4px, transparent 4px 7px);
}
.track i {
  background: var(--cyan);
  display: block;
  border-radius: inherit;
  height: 100%;
}
.track .full {
  background: var(--danger);
}
.warn {
  color: var(--warning);
}
@media (prefers-reduced-motion: no-preference) {
  .track i {
    transition: width 0.28s var(--ease);
  }
  .dial circle {
    transition: stroke-dasharray 0.28s var(--ease);
  }
}
@container resources (max-width:850px) {
  .capacity-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}
@container cap (max-width:410px) {
  .limit {
    font-size: 12px;
    gap: 4px;
    flex-wrap: wrap;
  }
  .limit b {
    font-size: 14px;
    margin-left: 3px;
  }
  .queue-tile {
    padding: 0 6px;
  }
  .queue-tile:last-child {
    padding-right: 0;
  }
  .worker-body {
    gap: 14px;
  }
  .bar {
    grid-template-columns: 64px 1fr 86px;
  }
}
</style>
