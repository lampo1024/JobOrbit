<script setup lang="ts">
import { computed, ref, nextTick, onActivated, onDeactivated, watch } from 'vue'
import {
  ArrowDownToLine,
  CalendarDays,
  CircleCheck,
  CirclePlay,
  CircleSlash,
  CircleX,
  List,
  Rows3,
  Pause,
  Activity,
  TimerOff,
  TriangleAlert,
  Terminal,
  SlidersHorizontal,
} from '@lucide/vue'
import { usePage } from '../../shared/dashboard'
import { contains, dateTime } from '../../shared/display'
import PageHeading from '../../shared/components/PageHeading.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import { executionDuration, connectionState as state, type ExecutionLogEntry } from './executionLog'

// 日志窗口由工作区唯一的 SSE 维护，切页时无需补查执行历史。
const { connection, executionLog, access, allows, navigate } = usePage(async () => {})
const active = ref(true)
const phases = {
  Started: { label: '开始执行', icon: CirclePlay },
  Running: { label: '执行中', icon: Activity },
  Succeeded: { label: '执行完成', icon: CircleCheck },
  Failed: { label: '执行失败', icon: CircleX },
  TimedOut: { label: '执行超时', icon: TimerOff },
  Cancelled: { label: '已取消', icon: CircleSlash },
  Interrupted: { label: '执行中断', icon: TriangleAlert },
}
const densities = [
  { id: 'compact', label: '紧凑', icon: List },
  { id: 'relaxed', label: '舒适', icon: Rows3 },
] as const
type Density = (typeof densities)[number]['id']
// 行距是个人阅读偏好，不写入影响所有管理员的节点配置。
const preference = 'joborbit:log-density:' + new URL('.', document.baseURI).pathname
const density = ref<Density>('compact')
try {
  if (localStorage.getItem(preference) === 'relaxed') density.value = 'relaxed'
} catch {
  // 浏览器禁用存储时，仍然可以在当前会话内切换。
}
const choices = [
  { label: '全部事件', value: '' },
  { label: '开始与执行中', value: 'running' },
  { label: '执行完成', value: 'success' },
  { label: '异常与取消', value: 'issues' },
]
const search = ref('')
const filter = ref('')
const following = ref(true)
const viewport = ref<HTMLElement>()
// 搜索覆盖整个内存窗口，但默认只挂载最近一段，避免高容量配置拖慢页面入场。
const segment = 150
const limit = ref(segment)
// 按事件对象记录顺序，区分同一次执行的不同阶段。窗口淘汰日志后不保留引用。
let arrivals = new WeakMap<ExecutionLogEntry, number>()
watch(
  executionLog,
  ({ entries, appendedCount }) => {
    if (!active.value || !appendedCount || document.hidden) return
    // 同批事件依次点亮，长批次在 180 毫秒内全部开始，正文不等待动画。
    const start = entries.length - Math.min(appendedCount, limit.value)
    for (let i = start; i < entries.length; i++)
      arrivals.set(entries[i], Math.min(i - start, 4) * 45)
  },
  { flush: 'sync' },
)
// 搜索、展开历史和返回缓存页重新挂载行时，不重播入场效果。
watch(
  [active, search, filter, limit],
  () => {
    arrivals = new WeakMap()
  },
  { flush: 'sync' },
)
const matched = computed(() =>
  !active.value
    ? []
    : executionLog.value.entries.filter((row) => {
        const category =
          row.phase === 'Started' || row.phase === 'Running'
            ? 'running'
            : row.phase === 'Succeeded'
              ? 'success'
              : 'issues'
        return (
          (!filter.value || category === filter.value) &&
          (!search.value ||
            contains([row.jobKey, row.jobName, row.executionId].join(' '), search.value))
        )
      }),
)
const visible = computed(() =>
  matched.value.slice(-limit.value).map((row) => {
    const local = dateTime(row.atUtc)
    return {
      row,
      delay: arrivals.get(row),
      day: local.slice(0, 10),
      time: local.slice(11) + '.' + String(new Date(row.atUtc).getMilliseconds()).padStart(3, '0'),
    }
  }),
)
function scrollToLatest() {
  const el = viewport.value
  if (el && following.value) el.scrollTop = el.scrollHeight
}
async function chooseDensity(value: Density) {
  if (density.value === value) return
  // 暂停跟随时保持正在阅读的那一行位置，避免切换行距后跳到另一段日志。
  const el = viewport.value
  const top = el?.getBoundingClientRect().top ?? 0
  const inset = el?.querySelector<HTMLElement>('.day')?.offsetHeight ?? 0
  const anchor =
    !following.value && el
      ? Array.from(el.querySelectorAll<HTMLElement>('.line')).find(
          (line) => line.getBoundingClientRect().top >= top + inset,
        )
      : undefined
  const position = anchor?.getBoundingClientRect().top ?? 0
  density.value = value
  try {
    localStorage.setItem(preference, value)
  } catch {
    // 不影响即时展示。
  }
  await nextTick()
  if (el && anchor) el.scrollTop += anchor.getBoundingClientRect().top - position
  else scrollToLatest()
}
function isolateExecution(id: string) {
  search.value = id
  filter.value = ''
}
function follow() {
  following.value = !following.value
  scrollToLatest()
}
async function showEarlier() {
  const el = viewport.value
  if (!el) return
  following.value = false
  const previous = el.scrollHeight
  limit.value += segment
  await nextTick()
  el.scrollTop += el.scrollHeight - previous
}
watch([search, filter], () => {
  limit.value = segment
  following.value = true
})
watch(visible, scrollToLatest, { flush: 'post' })
// 侧栏收起、窗口缩放或横竖屏切换都会改变换行位置，不必等待下一条推送才重新定位。
const resize = new ResizeObserver(scrollToLatest)
onActivated(() => {
  active.value = true
  if (viewport.value) resize.observe(viewport.value)
  void nextTick(scrollToLatest)
})
onDeactivated(() => {
  resize.disconnect()
  active.value = false
})
</script>
<template>
  <div class="es-page es-execution-log">
    <PageHeading title="实时执行日志">
      <template #status>
        <span role="status" :class="connection === 'live' ? 'es-live' : 'es-tag'">
          {{ state[connection] }}
        </span>
      </template>
      <UiButton
        v-if="access?.global && (allows('admin') || allows('audit'))"
        :icon="SlidersHorizontal"
        @click="navigate('settings', { logSettings: true })"
      >
        日志设置
      </UiButton>
    </PageHeading>
    <section class="es-panel log-panel" :class="density">
      <div class="log-tools">
        <UiInput
          v-model="search"
          search
          label="搜索实时执行日志"
          placeholder="任务名称、标识或执行 ID"
        />
        <UiSelect v-model="filter" label="筛选日志事件" :options="choices" />
        <div class="density" role="group" aria-label="日志行距">
          <UiButton
            v-for="item in densities"
            :key="item.id"
            variant="quiet"
            :icon="item.icon"
            :label="item.label + '行距'"
            :aria-pressed="density === item.id"
            @click="chooseDensity(item.id)"
          >
            <span>{{ item.label }}</span>
          </UiButton>
        </div>
        <UiButton
          class="follow"
          :icon="following ? Pause : ArrowDownToLine"
          :variant="following ? 'default' : 'primary'"
          :label="following ? '暂停跟随' : '跟随最新'"
          @click="follow"
        >
          <span>{{ following ? '暂停跟随' : '跟随最新' }}</span>
        </UiButton>
      </div>
      <section class="console">
        <div
          ref="viewport"
          class="stream"
          role="log"
          aria-label="任务执行事件"
          aria-live="off"
          @wheel.passive="
            (e) => {
              if (e.deltaY < 0) following = false
            }
          "
        >
          <div v-if="!visible.length" class="empty">
            <Terminal :size="24" />
            {{
              filter || search
                ? '没有符合条件的日志'
                : connection === 'live'
                  ? '等待任务开始执行…'
                  : state[connection]
            }}
          </div>
          <UiButton
            v-if="matched.length > limit"
            class="earlier"
            variant="text"
            @click="showEarlier"
          >
            加载更早的日志（剩余 {{ matched.length - limit }} 条）
          </UiButton>
          <template
            v-for="({ row, day, time, delay }, index) in visible"
            :key="row.executionId + '-' + row.attempt + '-' + row.phase"
          >
            <div v-if="day !== visible[index - 1]?.day" class="day">
              <span class="day-label">
                <CalendarDays :size="14" />
                {{ day }}
              </span>
              <span>执行阶段</span>
              <span>
                任务名称
                <span class="key-label">/ 标识</span>
              </span>
              <span class="elapsed">耗时</span>
              <span class="attempt">尝试</span>
              <span class="identity">执行 ID</span>
            </div>
            <div
              class="line"
              :style="delay == null ? undefined : { '--arrival-delay': delay + 'ms' }"
              :class="[
                row.phase,
                {
                  arriving: delay != null,
                  boundary:
                    index > 0 &&
                    (row.executionId !== visible[index - 1].row.executionId ||
                      row.attempt !== visible[index - 1].row.attempt),
                },
              ]"
            >
              <time :datetime="row.atUtc">
                <span class="ink">{{ time.slice(0, 8) }}</span>
                <span class="ink millis">{{ time.slice(8) }}</span>
              </time>
              <span class="phase">
                <component :is="phases[row.phase].icon" :size="14" aria-hidden="true" />
                <span class="ink">{{ phases[row.phase].label }}</span>
              </span>
              <div class="job" :data-es-tooltip="row.jobName + ' · ' + row.jobKey">
                <span class="name ink">{{ row.jobName }}</span>
                <span v-if="row.jobName !== row.jobKey" class="key ink">{{ row.jobKey }}</span>
                <span v-if="row.willRetry" class="retry ink">等待重试</span>
              </div>
              <span class="elapsed ink">{{ executionDuration(row.durationMs) }}</span>
              <span class="attempt ink">第 {{ row.attempt }} 次</span>
              <UiButton
                variant="text"
                class="identity"
                :label="'筛选本次执行 · ' + row.jobKey + ' · ' + row.executionId"
                @click="isolateExecution(row.executionId)"
              >
                <span class="ink">#{{ row.executionId.slice(0, 8) }}</span>
              </UiButton>
            </div>
          </template>
        </div>
      </section>
      <div class="hint">
        <span>
          当前节点 · {{ filter || search ? '匹配 ' : '' }}{{ matched.length }} 条 · 重启后清空
        </span>
        <span>点击执行 ID 筛选同一次执行</span>
      </div>
    </section>
  </div>
</template>
<style scoped>
.es-execution-log {
  flex: 1;
  min-height: 390px;
  grid-template-rows: auto minmax(0, 1fr);
}
.log-panel {
  container: logs / inline-size;
  display: flex;
  flex-direction: column;
  min-height: 0;
  padding: clamp(12px, 1.3vw, 18px);
  --line-height: 30px;
  --mobile-height: 54px;
}
.relaxed {
  --line-height: 40px;
  --mobile-height: 68px;
}
.log-tools {
  display: grid;
  grid-template-columns: minmax(0, 340px) 144px 1fr auto;
  gap: 10px;
  align-items: center;
  margin-bottom: 14px;
}
.density {
  display: flex;
  justify-self: end;
  padding: 3px;
  gap: 2px;
  background: var(--canvas);
  border-radius: 9px;
}
.density .es-button {
  height: 32px;
  min-height: 0;
  padding: 0 11px;
  font-size: 13px;
  border-radius: 7px;
}
.density .es-button[aria-pressed='true'] {
  color: var(--primary);
  background: var(--surface);
  box-shadow: 0 1px 5px #35496c1c;
}
.console {
  container-type: size;
  display: flex;
  flex: 1;
  min-height: 0;
  overflow: hidden;
  border-radius: 11px;
  color: var(--log-text, #dfebff);
  background: var(--log-surface, #101a2d);
  font-size: 13px;
  --mono: 'Cascadia Mono', Consolas, monospace;
}
.stream {
  --heading-height: 38px;
  --row-height: var(--line-height);
  flex: 1;
  min-width: 0;
  overflow-y: auto;
  overscroll-behavior: contain;
  scrollbar-color: #435373 transparent;
  scrollbar-width: thin;
  padding-bottom: 6px;
}
/* 跟随最新事件时，把容器不足一行的余量留在末尾，避免第一行文字被固定表头截断。 */
@supports (height: mod(100cqh, 30px)) {
  .stream {
    padding-bottom: calc(4px + mod(100cqh - var(--heading-height) - 4px, var(--row-height)));
  }
}
.empty {
  height: 100%;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: 10px;
  color: var(--log-hint, #a8bbd6);
}
.stream .earlier {
  color: var(--log-action, #93beff);
  width: 100%;
}
.stream .earlier:not(:disabled):hover {
  background: var(--log-hover, #1d304c);
}
.day,
.line {
  display: grid;
  grid-template-columns: 124px 100px minmax(0, 1fr) 104px 76px 94px;
  gap: 12px;
  align-items: center;
  padding-inline: 18px;
  line-height: 18px;
}
.day {
  position: sticky;
  z-index: 2;
  top: 0;
  height: var(--heading-height);
  background: var(--log-head, #1a2943);
  color: var(--log-secondary, #acbfd9);
  font-size: 12px;
  box-shadow: inset 0 -1px var(--log-line, #2d405e);
}
.day-label,
.phase,
.job {
  display: flex;
  align-items: center;
  min-width: 0;
  gap: 7px;
}
.day-label {
  color: var(--log-text, #d6e4fc);
  white-space: nowrap;
  font-variant-numeric: tabular-nums;
}
.line {
  min-height: var(--row-height);
  isolation: isolate;
  --phase: #b2c3de;
}
/* 各列共用视口坐标，让同一道亮线连续扫过字形。背景、图标和分隔线保持静止。 */
@media (prefers-reduced-motion: no-preference) and (forced-colors: none) {
  @supports (background-clip: text) or (-webkit-background-clip: text) {
    .line.arriving .ink {
      -webkit-background-clip: text;
      background-clip: text;
      background-size: 240vw 100%;
      background-attachment: fixed;
      background-repeat: no-repeat;
      animation: log-text-sweep 1100ms linear var(--arrival-delay);
    }
    @keyframes log-text-sweep {
      from,
      to {
        -webkit-text-fill-color: transparent;
        background-image: linear-gradient(
          96deg,
          currentColor 44%,
          var(--log-glint, #65dfff) 48.5%,
          #ffffff 50%,
          #abf1ff 51%,
          currentColor 54%
        );
      }
      from {
        background-position: -135vw center;
      }
      to {
        background-position: -5vw center;
      }
    }
  }
}
.boundary {
  box-shadow: inset 0 1px var(--log-line, #22314a);
}
.line:is(:hover, :focus-within) {
  background: var(--log-hover, #1b2c47);
}
time,
.key,
.line .identity {
  font: 13px/18px var(--mono);
  white-space: nowrap;
}
time {
  display: inline-flex;
  color: var(--log-secondary, #bdcde6);
}
.millis,
.key {
  color: var(--log-hint, #889eba);
}
.phase {
  color: var(--phase);
  font-size: 12px;
  font-weight: 500;
  white-space: nowrap;
}
.Running {
  --phase: #7ac7ff;
}
.Succeeded {
  --phase: #56dbb3;
}
.Failed,
.TimedOut {
  --phase: #ff949b;
  background: #ff556809;
}
.Cancelled,
.Interrupted {
  --phase: #ffd18b;
}
.job {
  gap: 10px;
}
.name,
.key {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.name {
  color: var(--log-text, #edf4ff);
}
.key {
  max-width: 45%;
  font-size: 12px;
}
.retry {
  flex: none;
  color: #ffd18b;
  font-size: 12px;
}
.elapsed {
  text-align: right;
  white-space: nowrap;
}
.line .elapsed {
  color: var(--phase);
  font-variant-numeric: tabular-nums;
}
.attempt {
  text-align: center;
  color: var(--log-hint, #a5b8d4);
  font-size: 12px;
  white-space: nowrap;
}
.identity {
  justify-self: end;
}
.day .identity {
  padding-right: 6px;
}
.line .identity {
  /* 仅放开行内操作的默认最小高度，避免按钮将紧凑行撑到 38px。 */
  min-height: 0;
  height: 26px;
  padding: 0 5px;
  color: var(--log-action, #99b7e3);
  border-radius: 5px;
}
.line .identity:not(:disabled):hover,
.line .identity:focus-visible {
  color: var(--log-text, #d6e8ff);
  background: var(--log-hover, #2d4569);
}
.hint {
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-top: 10px;
  font-size: 12px;
  color: var(--secondary);
}
@container logs (max-width:800px) {
  .line,
  .day {
    grid-template-columns: 108px 82px minmax(0, 1fr) 82px 56px 78px;
    gap: 7px;
    padding-inline: 12px;
  }
  .key,
  .key-label,
  .density .es-button span {
    display: none;
  }
  .density .es-button {
    padding: 0;
    width: 34px;
  }
  .log-tools {
    grid-template-columns: minmax(0, 1fr) 128px auto auto;
  }
}
@container logs (max-width:600px) {
  .stream {
    --heading-height: 32px;
    --row-height: var(--mobile-height);
  }
  .log-tools {
    grid-template-columns: minmax(0, 1fr) auto auto;
    gap: 8px;
    margin-bottom: 10px;
  }
  .log-tools > :first-child {
    grid-column: 1/-1;
  }
  .day {
    display: flex;
  }
  .day > span:not(.day-label),
  .hint > span:last-child {
    display: none;
  }
  .line {
    grid-template-columns: max-content minmax(0, 1fr) max-content;
    grid-template-areas: 'time phase id' 'job job cost';
    align-content: center;
    gap: 0 8px;
  }
  time {
    grid-area: time;
    font-size: 12px;
  }
  .phase {
    grid-area: phase;
    gap: 4px;
  }
  .identity {
    grid-area: id;
  }
  .line .identity {
    font-size: 12px;
    padding-inline: 2px;
  }
  .job {
    grid-area: job;
    gap: 5px;
  }
  .elapsed {
    grid-area: cost;
    font-size: 12px;
  }
  .attempt {
    grid-area: phase;
    justify-self: end;
  }
}
@container logs (max-width:405px) {
  .follow span {
    display: none;
  }
  .log-tools .follow {
    width: 38px;
    padding: 0;
  }
  .line {
    padding-inline: 9px;
    grid-template-columns: minmax(0, 1fr) 76px 72px;
    grid-template-areas: 'time phase id' 'job cost count';
  }
  .elapsed {
    grid-column: 2/-1;
    grid-row: 2;
    justify-self: start;
  }
  .attempt {
    grid-area: count;
    justify-self: end;
  }
  .line .identity {
    min-width: 68px;
  }
}
</style>
