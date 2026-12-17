<script setup lang="ts">
import { computed } from 'vue'
import { Layers, RotateCw, Cpu } from '@lucide/vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
import { useDashboard } from '../../shared/dashboard'
import { dateTime } from '../../shared/display'
import { usePalette } from '../appearance/usePalette'
import { isDarkPalette } from '../appearance/palettes'
import NextWakeDial from './NextWakeDial.vue'
const { snapshot, access } = useDashboard()
const { selected } = usePalette()
const dark = computed(() => isDarkPalette(selected.value))
const next = computed(() => dateTime(snapshot.value?.nextWakeAtUtc).split(' '))
// 分组账号只能看到授权范围内的运行数，不能据此推断全局剩余容量。
const occupancy = computed(() => {
  const data = snapshot.value
  return data?.maxWorkers ? Math.min(100, (data.running / data.maxWorkers) * 100) : 0
})
</script>
<template>
  <section class="es-panel summary">
    <div class="next" :class="{ dark, scheduled: !!next[1] }">
      <span class="caption">下次调度唤醒</span>
      <strong v-if="dark && next[1]" class="clock-time">
        <time :datetime="next[1]">{{ next[1].slice(0, 5) }}</time>
        <span>{{ next[1].slice(5) }}</span>
      </strong>
      <strong v-else>{{ next[1] ?? (access?.global ? '暂无计划' : '仅全局可见') }}</strong>
      <small>{{ next[1] ? next[0] : ' ' }}</small>
      <NextWakeDial v-if="dark" :time="next[1]" />
      <svg v-else viewBox="0 0 190 128" fill="none" aria-hidden="true">
        <defs>
          <linearGradient id="case" x2="0.7" y2="1">
            <stop stop-color="color-mix(in srgb, var(--primary) 21%, var(--surface))" />
            <stop
              offset=".47"
              stop-color="color-mix(in srgb, var(--primary) 55%, var(--surface))"
            />
            <stop offset="1" stop-color="var(--primary)" />
          </linearGradient>
          <linearGradient id="face" x2=".7" y2="1">
            <stop stop-color="#fff" />
            <stop offset="1" stop-color="color-mix(in srgb, var(--primary) 23%, var(--surface))" />
          </linearGradient>
        </defs>
        <ellipse
          cx="103"
          cy="70"
          rx="100"
          ry="31"
          transform="rotate(-24 103 70)"
          stroke="color-mix(in srgb, var(--primary) 38%, var(--surface))"
          stroke-dasharray="4 4"
        />
        <ellipse cx="109" cy="116" rx="50" ry="5" fill="var(--primary)" opacity=".09" />
        <g transform="rotate(19 109 64)">
          <ellipse cx="116" cy="61" rx="46" ry="52" fill="url(#case)" />
          <ellipse
            cx="107"
            cy="63"
            rx="46"
            ry="52"
            fill="url(#face)"
            stroke="white"
            stroke-width="2"
          />
          <ellipse
            cx="107"
            cy="63"
            rx="39"
            ry="44"
            fill="url(#face)"
            stroke="color-mix(in srgb, var(--primary) 46%, var(--surface))"
            stroke-width="2"
          />
          <path
            d="M107 26v5m0 64v5M74 63h4m58 0h4"
            stroke="color-mix(in srgb, var(--primary) 74%, var(--surface))"
            stroke-width="3"
            stroke-linecap="round"
          />
          <path
            d="m90 51 17 12 12-23"
            stroke="var(--primary)"
            stroke-linecap="round"
            stroke-linejoin="round"
            stroke-width="5"
          />
          <circle cx="107" cy="63" r="4" fill="var(--primary)" />
        </g>
        <path d="M13 105c12 34 174-26 181-85" stroke="white" stroke-width="2" />
        <circle cx="48" cy="113" r="4" fill="var(--primary)" />
        <circle
          cx="50"
          cy="33"
          r="5"
          fill="color-mix(in srgb, var(--primary) 30%, var(--surface))"
        />
      </svg>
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
  position: relative;
  isolation: isolate;
  background: linear-gradient(
    112deg,
    color-mix(in srgb, var(--primary) 5%, var(--surface)),
    color-mix(in srgb, var(--primary) 16%, var(--surface))
  );
  padding: 20px 24px;
  color: var(--secondary);
  font-size: 13px;
}
.next svg {
  position: absolute;
  z-index: -1;
  right: 0;
  height: 100%;
  width: 55%;
  top: 0;
}
.next strong {
  display: block;
  font-size: 29px;
  color: color-mix(in srgb, var(--primary) 38%, var(--text));
  line-height: 1.25;
  letter-spacing: 0.3px;
  margin: 6px 0 2px;
}
.next small {
  font-size: 12px;
}
.next.dark {
  background:
    radial-gradient(
      ellipse 44% 105% at 76% 47%,
      color-mix(in srgb, var(--primary) 12%, transparent),
      transparent
    ),
    linear-gradient(108deg, var(--surface), color-mix(in srgb, var(--canvas) 70%, var(--surface)));
  box-shadow: inset 0 -1px var(--line);
}
.dark .caption {
  display: flex;
  align-items: center;
  gap: 8px;
  font-weight: 500;
}
.dark.scheduled .caption::before {
  content: '';
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: var(--primary);
  box-shadow: 0 0 0 3px var(--tint);
}
.dark .clock-time {
  display: flex;
  color: var(--text);
  font-size: 31px;
  font-weight: 650;
  font-variant-numeric: tabular-nums;
  line-height: 1.17;
  letter-spacing: 0.5px;
}
.clock-time span {
  color: var(--primary);
}
.dark small {
  color: var(--muted);
  font-variant-numeric: tabular-nums;
  letter-spacing: 0.45px;
}
.dark svg {
  width: min(52%, calc(100% - 157px));
  max-width: 255px;
  right: 1%;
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
    padding-block: 14px;
  }
  .summary-list div {
    min-height: 42px;
  }
}
</style>
