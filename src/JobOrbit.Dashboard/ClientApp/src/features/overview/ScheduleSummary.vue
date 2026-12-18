<script setup lang="ts">
import { computed } from 'vue'
import { CalendarDays, Layers, RotateCw, Cpu } from '@lucide/vue'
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
// 分组账号只能看到授权范围内的运行数，不能据此推断全局剩余容量。
const occupancy = computed(() => {
  const data = snapshot.value
  return data?.maxWorkers ? Math.min(100, (data.running / data.maxWorkers) * 100) : 0
})
</script>
<template>
  <section class="es-panel summary">
    <div class="next">
      <div class="moment">
        <span class="caption">下次调度唤醒</span>
        <template v-if="next[1]">
          <time :datetime="target ?? undefined">
            {{ next[1].slice(0, 5) }}
            <span>{{ next[1].slice(5) }}</span>
          </time>
          <small>
            <CalendarDays :size="13" aria-hidden="true" />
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
        <span v-if="snapshot?.maxWorkers" class="meter">
          <i :style="{ width: occupancy + '%' }" />
        </span>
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
  overflow: hidden;
  display: flex;
  flex-direction: column;
}
.next {
  display: flex;
  align-items: center;
  justify-content: space-between;
  container: wake / inline-size;
  position: relative;
  min-height: 126px;
  overflow: hidden;
  background:
    radial-gradient(
      ellipse 55% 150% at 81% 56%,
      color-mix(in srgb, var(--primary) 15%, transparent),
      transparent
    ),
    linear-gradient(
      115deg,
      color-mix(in srgb, var(--primary) 3%, var(--surface)),
      color-mix(in srgb, var(--primary) 8%, var(--surface))
    );
  box-shadow: inset 0 -1px color-mix(in srgb, var(--primary) 9%, transparent);
  color: var(--secondary);
  font-size: 13px;
  font-variant-numeric: tabular-nums;
}
.moment {
  position: relative;
  z-index: 1;
  padding-left: clamp(14px, 5.6cqi, 26px);
  white-space: nowrap;
}
.caption {
  font-weight: 500;
  letter-spacing: 0.04em;
}
.moment time,
.moment strong {
  display: flex;
  color: color-mix(in srgb, var(--primary) 16%, var(--text));
  line-height: 1.25;
  font-weight: 680;
  font-size: clamp(26px, 8.4cqi, 34px);
  letter-spacing: -0.025em;
  margin: 5px 0 4px;
}
.moment time span {
  color: var(--primary);
}
.moment strong {
  font-size: 22px;
}
.moment small {
  display: flex;
  align-items: center;
  gap: 6px;
  font-size: 12px;
  letter-spacing: 0.025em;
}
.summary-list {
  display: grid;
  grid-template-rows: repeat(3, 1fr);
  padding: 8px 23px;
  flex: 1;
}
.summary-list div {
  display: flex;
  align-items: center;
  gap: 11px;
  color: var(--secondary);
  font-size: 13px;
  min-height: 45px;
}
.summary-list div + div {
  border-top: 1px solid var(--line);
}
.summary-list svg {
  width: 16px;
  color: var(--muted);
}
.summary-list strong {
  margin-left: auto;
  font-size: 16px;
  color: var(--text);
}
.summary-list small {
  color: var(--muted);
  font-weight: 500;
}
.meter {
  background: var(--tint);
  border-radius: 8px;
  height: 6px;
  flex: 1;
  max-width: 148px;
  margin-inline: 6px;
}
.meter i {
  display: block;
  height: 100%;
  border-radius: inherit;
  background: linear-gradient(90deg, var(--primary), var(--sky));
  transition: width 0.45s ease;
}
@media (min-width: 900px) and (max-height: 930px) {
  .next {
    min-height: 114px;
  }
  .summary-list div {
    min-height: 42px;
  }
}
</style>
