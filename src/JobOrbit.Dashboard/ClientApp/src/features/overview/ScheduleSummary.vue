<script setup lang="ts">
import { computed } from 'vue'
import { Layers, RotateCw, Cpu } from '@lucide/vue'
import UiMeter from '../../shared/components/UiMeter.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { useDashboard } from '../../shared/dashboard'
import { dateTime } from '../../shared/display'
import NextWakeDial from './NextWakeDial.vue'
const { snapshot, access, session } = useDashboard()
const target = computed(() => (access.value?.global ? snapshot.value?.nextWakeAtUtc : null))
const next = computed(() =>
  target.value && Number.isFinite(Date.parse(target.value))
    ? dateTime(target.value).split(' ')
    : [],
)
</script>
<template>
  <section class="es-panel summary">
    <div class="next">
      <div class="moment">
        <span class="caption">下次调度唤醒</span>
        <template v-if="next[1]">
          <time :datetime="target ?? undefined">
            {{ next[1] }}
          </time>
          <small>
            {{ next[0] }}
          </small>
        </template>
        <strong v-else>{{ access?.global ? '暂无计划' : '仅全局可见' }}</strong>
      </div>
      <NextWakeDial :target="next[1] ? target : null" :offset="session?.clockOffsetMs ?? 0" />
    </div>
    <div class="summary-list">
      <div>
        <Layers />
        时间队列
        <strong><UiAnimatedNumber :value="access?.global ? snapshot?.heapEntries : null" /></strong>
      </div>
      <div>
        <RotateCw />
        等待重试
        <strong><UiAnimatedNumber :value="snapshot?.retryWaiting" /></strong>
      </div>
      <div
        tabindex="0"
        :data-es-tooltip="
          access?.global
            ? '正在执行的任务数与调度器最大并发数'
            : '本组正在执行的任务数与调度器全局并发上限'
        "
      >
        <Cpu />
        {{ access?.global ? '并发占用' : '组内并发' }}
        <UiMeter
          v-if="snapshot?.maxWorkers"
          class="concurrency"
          :value="snapshot.running"
          :total="snapshot.maxWorkers"
          segmented
        />
        <strong>
          <UiAnimatedNumber :value="snapshot?.running" />
          <small v-if="snapshot?.maxWorkers">/ {{ snapshot.maxWorkers }}</small>
        </strong>
      </div>
    </div>
  </section>
</template>
<style scoped>
.summary {
  display: flex;
  flex-direction: column;
  container: wake / inline-size;
  padding: 0 var(--pad) 8px;
}
.next {
  flex: 1;
  display: grid;
  grid-template-columns: minmax(0, 1fr) clamp(116px, 46cqi, 156px);
  align-items: center;
  gap: 8px;
  padding: 16px 0;
}
.moment {
  display: grid;
  gap: 8px;
  color: var(--secondary);
}
.caption {
  font-size: 14px;
  font-weight: 500;
}
time {
  font-size: clamp(24px, 9cqi, 36px);
  font-weight: 500;
  line-height: 1.2;
  color: var(--text);
}
.moment small {
  font: 13px/20px var(--mono);
  color: var(--muted);
}
.summary-list {
  color: var(--secondary);
  font-size: 13px;
}
.summary-list > div {
  display: flex;
  align-items: center;
  gap: 8px;
  min-height: 44px;
  border-top: 1px solid var(--line);
}
.summary-list svg {
  width: 16px;
  height: 16px;
  color: var(--muted);
}
.summary-list strong {
  margin-left: auto;
  font-size: 16px;
  color: var(--text);
}
.summary-list small {
  font-weight: 400;
  color: var(--muted);
}
.concurrency {
  width: min(28%, 108px);
  margin-left: 4px;
  --meter-ink: var(--primary);
}
@container wake (max-width:240px) {
  .next {
    grid-template-columns: minmax(0, 1fr) 104px;
    gap: 4px;
  }
  time {
    font-size: 20px;
  }
  .concurrency {
    display: none;
  }
}
</style>
