<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { computed, ref, watch } from 'vue'
import { RefreshCw } from '@lucide/vue'
import { api } from '../../shared/api'
import UiButton from '../../shared/components/UiButton.vue'
import CronSummary from './CronSummary.vue'

const props = defineProps<{
  expression: string
  timeZone: string
  startAtUtc?: string | null
  limits?: object
}>()
const refresh = ref(0)
const loading = ref(false)
const failed = ref(false)
const times = ref<string[]>([])
const query = computed(() => {
  const params = new URLSearchParams({ cron: props.expression, timeZoneId: props.timeZone })
  if (props.startAtUtc) params.set('startAtUtc', props.startAtUtc)
  if (props.limits) params.set('limits', JSON.stringify(props.limits))
  return params.toString()
})

// Cronos 对日期和星期取交集，统一使用服务端预览，不能拼接五段 Unix 预览和秒规则。
watch(
  [query, refresh],
  ([params], _, onCleanup) => {
    loading.value = true
    failed.value = false
    times.value = []
    let active = true
    const timer = setTimeout(async () => {
      try {
        const result = await api<string[]>('triggers/cron-preview?' + params)
        if (active) times.value = result
      } catch {
        if (active) failed.value = true
      } finally {
        if (active) loading.value = false
      }
    }, 160)
    // 连续更换预设或时区时，旧结果即使较晚到达也不能覆盖新配置。
    onCleanup(() => {
      active = false
      clearTimeout(timer)
    })
  },
  { immediate: true },
)

// 服务端已将每次时间转换至调度时区。按返回的日历日期取星期，避免浏览器再换算一次时区。
const runs = computed(() =>
  times.value.map((iso) => {
    const date = iso.slice(0, 10)
    return {
      iso,
      date,
      weekday: '周' + '日一二三四五六'[new Date(date).getUTCDay()],
      time: iso.slice(11, 19),
      offset: 'UTC' + (iso.endsWith('Z') ? '+00:00' : iso.slice(-6)),
    }
  }),
)
</script>
<template>
  <div class="cron-preview" :class="{ 'with-settings': !!$slots.default }">
    <div class="schedule">
      <slot />
      <CronSummary :expression="expression" :time-zone="timeZone" />
    </div>
    <div class="times">
      <div class="heading">
        <strong>未来 5 次运行时间</strong>
        <UiButton variant="text" :icon="RefreshCw" :disabled="loading" @click="refresh++">
          刷新预览
        </UiButton>
      </div>
      <div class="results" :aria-busy="loading" aria-live="polite">
        <UiLoading v-if="loading" label="正在计算运行时间" />
        <p v-else-if="failed" class="error">预览失败，请检查执行周期和时区后重试。</p>
        <p v-else-if="!runs.length">该规则没有可匹配的未来日期，请检查月份和日期。</p>
        <ol v-else>
          <li v-for="(run, index) in runs" :key="run.iso">
            <span class="index">{{ index + 1 }}</span>
            <time :datetime="run.iso">
              {{ run.date }}
              <span>{{ run.weekday }}</span>
              <strong>{{ run.time }}</strong>
            </time>
            <span class="offset">{{ run.offset }}</span>
          </li>
        </ol>
      </div>
    </div>
  </div>
</template>
<style scoped>
.cron-preview {
  min-width: 0;
  font-size: 13px;
  color: var(--text);
}
.schedule {
  min-width: 0;
  display: grid;
  align-content: start;
  gap: 12px;
}
.with-settings {
  border-top: 1px solid var(--line);
  padding-top: 12px;
}
@media (min-width: 740px) {
  /* 只有弹窗传入执行周期控件。独立预览抽屉仍按单列显示。 */
  .with-settings {
    display: grid;
    grid-template-columns: minmax(0, 1.1fr) minmax(0, 1fr);
    gap: 24px;
  }
  .with-settings .heading {
    margin: -5px 0 5px;
  }
  .with-settings .schedule {
    gap: 14px;
  }
}
.heading,
li,
time {
  display: flex;
  align-items: center;
}
.heading {
  margin: 8px 0 4px;
  justify-content: space-between;
}
.results {
  background: var(--canvas);
  border-radius: 10px;
  padding: 4px 14px;
  font-variant-numeric: tabular-nums;
  min-height: 152px;
}
p,
ol {
  margin: 0;
  padding: 0;
}
p {
  padding: 12px 0;
  color: var(--secondary);
}
.error {
  color: var(--danger);
}
li {
  gap: 12px;
  min-height: 29px;
}
li + li {
  border-top: 1px solid var(--line);
}
time {
  gap: 14px;
}
span {
  color: var(--secondary);
  font-size: 12px;
}
.index {
  text-align: center;
  width: 18px;
  line-height: 18px;
  color: var(--primary);
}
.offset {
  margin-left: auto;
}
@media (min-width: 740px) and (max-width: 880px) {
  .with-settings {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 16px;
  }
  .results {
    padding-inline: 8px;
  }
  li,
  time {
    gap: 8px;
  }
}
@media (max-width: 520px) {
  .with-settings {
    padding-top: 8px;
  }
  .schedule {
    gap: 8px;
  }
  .results {
    padding: 4px 8px;
    min-height: 138px;
  }
  li {
    min-height: 26px;
  }
  li,
  time {
    gap: 6px;
  }
  li {
    flex-wrap: wrap;
  }
  .index {
    display: none;
  }
  .offset {
    font-size: 11px;
  }
}
</style>
