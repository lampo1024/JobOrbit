<script setup lang="ts">
import { computed, onMounted, ref, shallowRef, watch } from 'vue'
import { CircleCheck, Trash2, RefreshCw } from '@lucide/vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { errorMessage, jobState } from '../../shared/display'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiButton from '../../shared/components/UiButton.vue'
import { groupLabel } from '../groups/groupLabels'
import type { SetupSample } from '../identity/identity'

/** 目录只携带可展示信息，实际定义由服务端按标识取得。 */
interface Sample extends SetupSample {
  status: string | null
}
/** 仅按本次事务的实际写入数量反馈结果，两个窗口的勾选可能重叠。 */
interface AddedSamples {
  added: number
  skipped: number
  remembered: boolean
}
defineEmits<{ close: [] }>()
const { jobs, busy } = useDashboard()
const catalog = shallowRef<Sample[]>([])
const chosen = ref<string[]>([])
const loading = ref(true)
const error = ref('')
let notice = ''
async function load() {
  loading.value = true
  error.value = ''
  try {
    catalog.value = await api<Sample[]>('jobs/samples')
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
onMounted(load)

// 弹窗打开期间如果其他管理员先添加了同一任务，直接使用任务变更推送锁定该项。
const samples = computed(() => {
  const byKey = new Map(catalog.value.map((item) => [item.key, item]))
  for (const job of jobs.value) {
    const item = byKey.get(job.definition.key)
    if (item) byKey.set(item.key, { ...item, status: jobState(job.status) })
  }
  return [...byKey.values()]
})
const groups = computed(() => {
  const grouped = new Map<string, Sample[]>()
  for (const item of samples.value) {
    const list = grouped.get(item.group) ?? []
    list.push(item)
    grouped.set(item.group, list)
  }
  return grouped
})
const available = computed(() => samples.value.filter((x) => !x.status).map((x) => x.key))
const occupied = computed(() => samples.value.length - available.value.length)
const recycled = computed(() => samples.value.some((x) => x.status === 'Deleted'))
const limit = computed(() => Math.min(100, available.value.length))
watch(available, (keys) => {
  chosen.value = chosen.value.filter((key) => keys.includes(key))
})
function toggle(key: string, checked: boolean) {
  if (checked && chosen.value.length < limit.value) chosen.value.push(key)
  else if (!checked) chosen.value = chosen.value.filter((id) => id !== key)
}
async function submit() {
  const keys = chosen.value.filter((key) => available.value.includes(key))
  if (!keys.length) throw new Error('请先选择可添加的示例。')
  const result = await api<AddedSamples>('jobs/samples', 'POST', { sampleKeys: keys })
  notice = result.added ? '已添加 ' + result.added + ' 个示例任务' : '所选示例已存在'
  if (result.skipped) notice += '，已跳过 ' + result.skipped + ' 个'
  if (!result.remembered) notice += '。内存模式未能保存重启选项，请检查账号目录权限。'
}
</script>

<template>
  <UiDialog
    title="添加示例任务"
    :width="820"
    compact
    :action="chosen.length ? '添加所选（' + chosen.length + '）' : '添加所选'"
    :confirm-disabled="!chosen.length || loading"
    :dismiss-only="!loading && !available.length"
    :submit="submit"
    :success-message="() => notice"
    @close="$emit('close')"
  >
    <div class="example-picker">
      <div v-if="loading" class="message" role="status">正在加载示例任务…</div>
      <div v-else-if="error" class="message" role="alert">
        {{ error }}
        <UiButton variant="text" :icon="RefreshCw" @click="load">重试</UiButton>
      </div>
      <div v-else-if="!samples.length" class="message">当前分组没有可用的示例任务。</div>
      <template v-else>
        <div class="summary">
          <span role="status">
            <b v-if="!available.length">全部 {{ occupied }} 个示例均已存在</b>
            <template v-else>
              <b>{{ available.length }} 个可添加</b>
              · {{ occupied }} 个已存在
            </template>
          </span>
          <UiButton
            v-if="limit"
            variant="text"
            :disabled="busy"
            @click="chosen = chosen.length === limit ? [] : available.slice(0, limit)"
          >
            {{
              chosen.length === limit
                ? '清空选择'
                : available.length > 100
                  ? '选择前 100 项'
                  : '全选可添加项'
            }}
          </UiButton>
        </div>
        <p class="note">
          {{
            available.length
              ? '添加后立即启用，定时任务将按规则运行。'
              : '已有任务及其触发器不会被覆盖。'
          }}{{ recycled ? '回收站中的任务可在回收站恢复。' : '' }}
        </p>
        <section v-for="[group, items] in groups" :key="group">
          <h3>
            {{ groupLabel(group) }}
            <span>{{ items.length }}</span>
          </h3>
          <div class="choices">
            <template v-for="item in items" :key="item.key">
              <div v-if="item.status" class="existing">
                <div class="name">
                  <strong>{{ item.name || item.key }}</strong>
                  <span v-if="item.status === 'Deleted'" class="recycled">
                    <Trash2 :size="13" />
                    回收站
                  </span>
                  <span v-else>
                    <CircleCheck :size="13" />
                    {{ item.status === 'Paused' ? '已暂停' : '已添加' }}
                  </span>
                </div>
                <small>{{ item.description }}</small>
              </div>
              <UiCheck
                v-else
                class="option"
                :class="{ picked: chosen.includes(item.key) }"
                :model-value="chosen.includes(item.key)"
                :label="item.name || item.key"
                :disabled="busy || (chosen.length >= limit && !chosen.includes(item.key))"
                @update:model-value="toggle(item.key, $event)"
              >
                <span>
                  <strong>{{ item.name || item.key }}</strong>
                  <small>{{ item.description }}</small>
                </span>
              </UiCheck>
            </template>
          </div>
        </section>
      </template>
    </div>
  </UiDialog>
</template>
<style scoped>
.example-picker {
  container: picker / inline-size;
  /* 小屏时 HYS 的浮动滚动条覆盖内容右缘，给选择按钮和卡片边线留出空间。 */
  padding-right: 10px;
  color: var(--text);
  font-size: 13px;
}
.summary,
.name,
.name span,
h3,
.message {
  display: flex;
  align-items: center;
  gap: 6px;
}
.summary,
.name {
  justify-content: space-between;
}
.summary {
  color: var(--secondary);
  min-height: 30px;
}
.summary b {
  font-size: 14px;
  color: var(--text);
}
.summary .es-button {
  height: 30px;
}
.note,
small {
  color: var(--secondary);
  font-size: 12px;
  line-height: 1.55;
  margin: 3px 0 0;
}
h3 {
  margin: 16px 0 8px;
  font-size: 13px;
  font-weight: 600;
}
h3 span {
  color: var(--muted);
  font-size: 12px;
  font-weight: 500;
}
.choices {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 8px;
}
.choices .option,
.existing {
  width: 100%;
  min-width: 0;
  border-radius: 10px;
  border: 1px solid var(--line);
  padding: 10px 12px;
  color: var(--text);
  background: var(--surface);
}
.choices .option {
  display: flex;
  gap: 10px;
  align-items: center;
  transition:
    background 0.16s,
    border-color 0.16s;
}
.choices .option:is(:hover, :focus-within, .picked) {
  border-color: color-mix(in srgb, var(--primary) 58%, var(--surface));
  background: var(--tint);
}
strong,
small {
  display: block;
  white-space: normal;
  overflow-wrap: anywhere;
}
strong {
  font-weight: 600;
  line-height: 1.5;
  font-size: 13px;
}
small {
  font-weight: 400;
}
.existing {
  background: var(--subtle);
  color: var(--secondary);
}
.name span {
  color: var(--green);
  font-size: 12px;
  white-space: nowrap;
  gap: 4px;
}
.name .recycled {
  color: var(--muted);
}
@container picker (max-width:600px) {
  .choices {
    grid-template-columns: minmax(0, 1fr);
  }
  .summary {
    flex-wrap: wrap;
  }
}
</style>
