<script setup lang="ts">
import UiLoading from '../../shared/components/UiLoading.vue'
import { computed, onMounted, ref, shallowRef, watch } from 'vue'
import { RefreshCw } from '@lucide/vue'
import { api } from '../../shared/api'
import { useDashboard } from '../../shared/dashboard'
import { errorMessage, jobState } from '../../shared/display'
import UiDialog from '../../shared/components/UiDialog.vue'
import SampleChoices from './SampleChoices.vue'
import UiButton from '../../shared/components/UiButton.vue'
import type { SetupSample } from '../identity/identity'

/** 目录只携带可展示信息，实际定义由服务端按标识取得。 */
interface Sample extends SetupSample {
  status: string | null
  triggerTarget?: string | null
}
/** 仅按本次事务的实际写入数量反馈结果，两个窗口的勾选可能重叠。 */
interface AddedSamples {
  added: number
  triggers: number
  repaired: number
  skipped: number
  remembered: boolean
}
const props = defineProps<{ schedules: ReadonlyMap<string, unknown> }>()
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
    if (!item) continue
    const status = jobState(job.status)
    // 只有服务端核准的原任务可补建。另一个窗口添加规则后，利用列表已有的推送索引立即锁定。
    const repair =
      item.triggerTarget === job.id && status === 'Active' && !props.schedules.has(job.id)
    byKey.set(item.key, { ...item, status: repair ? null : status })
  }
  return [...byKey.values()]
})
const available = computed(() => samples.value.filter((x) => !x.status).map((x) => x.key))
const occupied = computed(() => samples.value.length - available.value.length)
const repairs = computed(() => samples.value.filter((x) => !x.status && x.triggerTarget))
const action = computed(() => {
  const count = repairs.value.filter((x) => chosen.value.includes(x.key)).length
  const added = chosen.value.length - count
  if (!count) return added ? `添加所选（${added}）` : '添加所选'
  return added ? `新增 ${added} 项并补建 ${count} 条规则` : `补建 ${count} 个触发器`
})
const recycled = computed(() => samples.value.some((x) => x.status === 'Deleted'))
const limit = computed(() => Math.min(100, available.value.length))
watch(available, (keys) => {
  chosen.value = chosen.value.filter((key) => keys.includes(key))
})
async function submit() {
  const keys = chosen.value.filter((key) => available.value.includes(key))
  if (!keys.length) throw new Error('请先选择可添加的示例。')
  const triggerTargets = Object.fromEntries(
    repairs.value.filter((x) => keys.includes(x.key)).map((x) => [x.key, x.triggerTarget]),
  )
  const result = await api<AddedSamples>('jobs/samples', 'POST', {
    sampleKeys: keys,
    triggerTargets,
  })
  const messages = []
  if (result.added) messages.push(`已添加 ${result.added} 个示例任务`)
  if (result.triggers) {
    const action = result.repaired === result.triggers ? '已补建' : '已创建'
    messages.push(`${action} ${result.triggers} 个触发器`)
  }
  notice = messages.join('，') || '所选示例已存在或状态已变化'
  if (result.skipped) notice += '，已跳过 ' + result.skipped + ' 个'
  if (!result.remembered) notice += '。内存模式未能保存重启选项，请检查账号目录权限。'
}
</script>

<template>
  <UiDialog
    title="添加示例任务"
    :width="820"
    compact
    :action="action"
    :confirm-disabled="!chosen.length || loading"
    :dismiss-only="!loading && !available.length"
    :submit="submit"
    :success-message="() => notice"
    @close="$emit('close')"
  >
    <div class="example-picker">
      <UiLoading v-if="loading" class="message" label="正在加载示例任务" />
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
              <b>{{ available.length - repairs.length }} 个可添加</b>
              <template v-if="repairs.length">· {{ repairs.length }} 个可补建触发器</template>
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
            repairs.length
              ? '勾选「补建触发器」会为原任务启用下方规则，保留原任务及执行历史。'
              : available.length
                ? '添加后同时创建对应的触发器，任务将按下方规则执行。'
                : '已有任务及其触发器不会被覆盖。'
          }}{{ recycled ? '回收站中的任务可在回收站恢复。' : '' }}
        </p>
        <SampleChoices :options="samples" :busy="busy" v-model="chosen" :limit="limit" />
      </template>
    </div>
  </UiDialog>
</template>
<style scoped>
.example-picker {
  /* 小屏时 HYS 的浮动滚动条覆盖内容右缘，给选择按钮和卡片边线留出空间。 */
  padding-right: 10px;
  color: var(--text);
  font-size: 13px;
}
.summary,
.message {
  display: flex;
  align-items: center;
  gap: 6px;
}
.summary {
  justify-content: space-between;
  flex-wrap: wrap;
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
.note {
  color: var(--secondary);
  font-size: 12px;
  line-height: 1.55;
  margin: 3px 0 0;
}
</style>
