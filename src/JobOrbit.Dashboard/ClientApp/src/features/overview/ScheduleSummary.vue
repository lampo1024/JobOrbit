<script setup lang="ts">
import { computed } from 'vue'
import { CalendarDays, Layers, RotateCw, Cpu } from '@lucide/vue'
import UiMeter from '../../shared/components/UiMeter.vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { useDashboard } from '../../shared/dashboard'
import { dateTime } from '../../shared/display'
import OrbitSky from '../../shared/components/OrbitSky.vue'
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
      <OrbitSky />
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
  --base: var(--primary);
  --hue: color-mix(in srgb, var(--base) 57%, #151c56);
  display: flex;
  flex-direction: column;
  overflow: hidden;
  border-color: color-mix(in srgb, var(--primary) 32%, #14254a);
  background:
    radial-gradient(
      ellipse 73% 100% at 83% 16%,
      color-mix(in srgb, var(--base) 84%, #64cbf3),
      transparent 78%
    ),
    linear-gradient(145deg, #111c47, var(--hue) 60%, #162458);
  color: #dfeaff;
}
:root[data-palette-mode='dark'] .summary {
  --base: color-mix(in srgb, var(--primary) 39%, #0b1b45);
}
.next {
  --primary: #a4ceff;
  --surface: #192d62;
  --accent: #c3baff;
  --sky: #69f5ff;
  --text: #fff;
  --secondary: #dbe9ff;
  display: flex;
  align-items: center;
  position: relative;
  isolation: isolate;
  flex: 1;
  min-height: 166px;
  container: wake / inline-size;
}
.moment {
  position: relative;
  padding-left: clamp(17px, 5.6cqi, 28px);
  white-space: nowrap;
  font-size: 13px;
}
.caption {
  font-weight: 550;
  letter-spacing: 0.04em;
}
.moment time,
.moment strong {
  display: flex;
  line-height: 1.2;
  font-weight: 660;
  font-size: clamp(25px, 8.6cqi, 38px);
  color: white;
  letter-spacing: -0.035em;
  margin: 7px 0;
}
.moment time span {
  color: #a4ecff;
}
.moment small {
  display: flex;
  align-items: center;
  gap: 6px;
  letter-spacing: 0.035em;
  font-size: 12px;
}
.moment strong {
  font-size: 20px;
}
.summary-list {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  margin: 0 14px 14px;
  background: linear-gradient(120deg, #ffffff17, #ffffff08);
  border: 1px solid #ffffff2e;
  border-radius: 11px;
  padding: 4px 15px;
}
.summary-list div {
  display: flex;
  align-items: center;
  gap: 8px;
  min-height: 47px;
  font-size: 13px;
}
.summary-list div:first-child {
  padding-right: 14px;
  position: relative;
}
.summary-list div:first-child:after {
  content: '';
  position: absolute;
  right: 0;
  height: 18px;
  border-right: 1px solid #ffffff38;
}
.summary-list div:nth-child(2) {
  padding-left: 14px;
}
.summary-list div:last-child {
  grid-column: 1/-1;
  border-top: 1px solid #ffffff23;
}
.summary-list svg {
  width: 16px;
  color: #bcdaff;
}
.summary-list strong {
  color: #fff;
  font-size: 17px;
  margin-left: auto;
}
.summary-list small {
  font-size: 13px;
  font-weight: 500;
  opacity: 0.8;
}
.concurrency {
  --meter-height: 7px;
  --meter-track: #ffffff2b;
  --meter-ink: linear-gradient(90deg, #6da8ff, #60fff4);
  flex: 1;
  margin: 0 5px;
}
@container overview (max-width:970px) {
  .summary-list {
    padding-inline: 10px;
    margin: 0 10px 10px;
  }
  .summary-list div {
    gap: 5px;
    font-size: 12px;
  }
}
@container overview (max-width:320px) {
  .summary-list div:not(:last-child) svg {
    display: none;
  }
}
</style>
