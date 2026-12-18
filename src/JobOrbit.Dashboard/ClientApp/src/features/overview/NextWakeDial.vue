<script setup lang="ts">
import {
  computed,
  onActivated,
  onBeforeUnmount,
  onDeactivated,
  onMounted,
  shallowRef,
  useId,
  watch,
} from 'vue'
import { wakeCountdown } from './overviewStats'
const props = defineProps<{ target?: string | null; offset: number }>()
const id = useId()
const deadline = computed(() => Date.parse(props.target ?? ''))
const remaining = shallowRef<ReturnType<typeof wakeCountdown>>(null)
const shifted = computed(() => Math.min(60, remaining.value?.seconds ?? 0))
let timer: ReturnType<typeof setTimeout> | undefined
let active = false

// 每次只预约下一个数字变化的边界，休眠恢复与目标更新都以绝对时间为准，不触发网络请求。
function update() {
  clearTimeout(timer)
  if (!active || document.hidden) return
  const now = Date.now() + props.offset
  const left = wakeCountdown(deadline.value, now)
  remaining.value = left
  if (left?.seconds) {
    const delay = deadline.value - now - (left.seconds - 1) * 1000
    timer = setTimeout(update, Math.max(16, Math.ceil(delay)))
  }
}
function start() {
  if (active) return
  active = true
  document.addEventListener('visibilitychange', update)
  update()
}
function stop() {
  active = false
  clearTimeout(timer)
  document.removeEventListener('visibilitychange', update)
}
watch([deadline, () => props.offset], update)
onMounted(start)
onActivated(start)
onDeactivated(stop)
onBeforeUnmount(stop)
</script>

<template>
  <div class="dial" :class="{ idle: !remaining }">
    <svg viewBox="0 0 232 122" fill="none" aria-hidden="true">
      <defs>
        <linearGradient :id="id + '-rim'" x1="0%" y1="0%" x2="78%" y2="92%">
          <stop stop-color="var(--sky)" />
          <stop offset=".58" stop-color="var(--primary)" />
          <stop offset="1" stop-color="var(--accent)" />
        </linearGradient>
        <linearGradient :id="id + '-face'" x1="0%" y1="0%" x2="55%" y2="100%">
          <stop stop-color="var(--surface)" />
          <stop offset="1" stop-color="color-mix(in srgb, var(--primary) 5%, var(--surface))" />
        </linearGradient>
      </defs>
      <g transform="translate(116 61)">
        <g transform="rotate(-20)">
          <ellipse rx="111" ry="31" stroke="var(--primary)" opacity=".28" stroke-dasharray="3 5" />
          <ellipse rx="99" ry="25" stroke="var(--primary)" opacity=".26" />
          <circle cx="-90" cy="10.5" r="6" fill="var(--primary)" opacity=".13" />
          <circle cx="-90" cy="10.5" r="3" fill="var(--primary)" />
          <circle cx="84" cy="-13" r="2.4" fill="var(--sky)" />
        </g>
        <circle cx="-80" cy="-26" r="2" fill="var(--primary)" opacity=".5" />
        <circle cx="74" cy="38" r="1.5" fill="var(--primary)" opacity=".65" />
        <circle r="56" fill="var(--surface)" fill-opacity=".42" class="shadow" />
        <circle r="55.5" stroke="var(--surface)" stroke-opacity=".75" />
        <circle
          r="51"
          :fill="'url(#' + id + '-face)'"
          stroke="var(--primary)"
          stroke-opacity=".13"
          stroke-width="3.5"
        />
        <g v-if="remaining" stroke-linecap="round">
          <!-- 外圈表示最后一分钟。更长的等待以完整圆环衬托精确的数字读数。 -->
          <circle
            r="51"
            pathLength="60"
            transform="rotate(-90)"
            :stroke="'url(#' + id + '-rim)'"
            stroke-width="3.5"
            stroke-dasharray="60"
            :stroke-dashoffset="60 - shifted"
            class="arc"
          />
          <g v-if="shifted" class="point" :style="{ transform: 'rotate(' + shifted * 6 + 'deg)' }">
            <circle cy="-51" r="6" fill="var(--primary)" opacity=".17" />
            <circle
              cy="-51"
              r="3.8"
              fill="var(--primary)"
              stroke="var(--surface)"
              stroke-width="1.5"
            />
          </g>
        </g>
        <path
          v-for="n in 60"
          :key="n"
          :transform="'rotate(' + n * 6 + ')'"
          :d="n % 5 ? 'M0 -45v1.5' : 'M0 -45v4'"
          stroke="var(--primary)"
          :opacity="n % 5 ? 0.22 : 0.6"
          :stroke-width="n % 5 ? 1 : 1.6"
          stroke-linecap="round"
        />
        <g v-if="!remaining" stroke="var(--primary)" stroke-width="3.3" stroke-linecap="round">
          <path d="M-14 -12L0 0L16 -19" />
          <circle r="2.5" fill="var(--primary)" />
        </g>
      </g>
    </svg>
    <div
      v-if="remaining"
      class="readout"
      role="timer"
      aria-live="off"
      :aria-label="
        '距离下次调度唤醒 ' + (remaining.days ? remaining.days + ' 天 ' : '') + remaining.time
      "
    >
      <span>{{ remaining.days ? '还剩 ' + remaining.days + ' 天' : '倒计时' }}</span>
      <strong :class="{ long: remaining.time.length > 5 }">{{ remaining.time }}</strong>
    </div>
  </div>
</template>

<style scoped>
.dial {
  position: absolute;
  right: clamp(-16px, calc(15cqi - 58px), 8%);
  width: clamp(178px, 55cqi, 236px);
  top: 50%;
  transform: translateY(-50%);
  container-type: inline-size;
  display: grid;
  place-items: center;
  pointer-events: none;
}
svg {
  display: block;
  width: 100%;
}
.shadow {
  filter: drop-shadow(0 5px 7px color-mix(in srgb, var(--primary) 16%, transparent));
}
.idle {
  opacity: 0.68;
}
.readout {
  position: absolute;
  display: grid;
  justify-items: center;
  gap: 1px;
  font-size: clamp(10px, 5.2cqi, 12px);
  color: var(--secondary);
  line-height: 1.25;
}
.readout strong {
  font-size: 9.5cqi;
  color: var(--text);
  font-weight: 680;
  letter-spacing: -0.04em;
  font-variant-numeric: tabular-nums;
}
.readout .long {
  font-size: 6.7cqi;
}
@media (prefers-reduced-motion: no-preference) {
  .arc {
    transition: stroke-dashoffset 450ms ease;
  }
  .point {
    transition: transform 450ms ease;
  }
}
@media (min-width: 900px) and (max-height: 930px) {
  .dial {
    max-width: 211px;
  }
}
@container wake (max-width: 285px) {
  .dial {
    width: 161px;
    right: -24px;
  }
}
</style>
