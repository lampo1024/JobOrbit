<script setup lang="ts">
import { computed } from 'vue'
import UiTimeDial from '../../shared/components/UiTimeDial.vue'
import { useDisplayClock } from '../../shared/useDisplayClock'

const props = defineProps<{ setup: boolean; percent: number; failed: boolean }>()
// 登录前仅显示浏览器本地时间。进入安装向导后停掉时钟，进度只取自服务端事件。
const now = useDisplayClock(() => !props.setup)
const current = computed(() => new Date(now.value))
const date = new Intl.DateTimeFormat('zh-CN', { month: 'long', day: 'numeric', weekday: 'short' })
</script>
<template>
  <UiTimeDial
    class="clock"
    :class="{ failed }"
    :divisions="setup ? 100 : 60"
    :fraction="setup ? percent / 100 : undefined"
    aria-hidden="true"
  >
    <template #hands>
      <g
        v-if="!setup"
        text-anchor="middle"
        fill="var(--secondary)"
        font-size="9"
        font-family="var(--mono)"
      >
        <text y="-62">12</text>
        <text x="64" y="3">3</text>
        <text y="68">6</text>
        <text x="-64" y="3">9</text>
        <g stroke="var(--text)" stroke-linecap="round">
          <path
            d="M0 3V-36"
            stroke-width="4"
            :transform="'rotate(' + (current.getHours() * 30 + current.getMinutes() / 2) + ')'"
          />
          <path
            d="M0 4V-55"
            stroke-width="2.6"
            :transform="'rotate(' + current.getMinutes() * 6 + ')'"
          />
        </g>
        <g :transform="'rotate(' + current.getSeconds() * 6 + ')'">
          <path d="M0 16V-83" stroke="var(--primary)" stroke-width="1.2" />
          <circle cy="-83" r="2.2" fill="var(--primary)" />
        </g>
        <circle r="3" fill="var(--primary)" />
      </g>
    </template>
    <template v-if="setup">
      <span>初始化进度</span>
      <strong>
        {{ percent }}
        <small>%</small>
      </strong>
    </template>
  </UiTimeDial>
  <time v-if="!setup" :datetime="current.toISOString()">
    <span>{{ date.format(current) }} · 本地时间</span>
    <bdi>{{ current.toTimeString().slice(0, 8) }}</bdi>
  </time>
</template>
<style scoped>
.clock {
  width: clamp(232px, min(28vw, 42dvh), 400px);
}
.failed {
  --primary: var(--danger);
}
span,
time {
  font-size: 14px;
  color: var(--secondary);
}
strong {
  font-size: 20cqi;
  font-weight: 500;
  line-height: 1.1;
}
small {
  font-size: 0.45em;
  color: var(--secondary);
  margin-left: 4px;
}
time {
  display: flex;
  align-items: center;
  gap: 12px;
}
bdi {
  font: 16px/24px var(--mono);
  color: var(--text);
}
@media (max-width: 850px) {
  .clock {
    width: 112px;
  }
  span,
  time {
    display: none;
  }
}
</style>
