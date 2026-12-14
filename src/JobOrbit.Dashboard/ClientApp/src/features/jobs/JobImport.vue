<script setup lang="ts">
import { ref, watch } from 'vue'
import { HysUpload } from 'hys-ui'
import { FileCheck2 } from '@lucide/vue'
import { api } from '../../shared/api'
import { errorMessage } from '../../shared/display'
import UiButton from '../../shared/components/UiButton.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import { useDashboard } from '../../shared/dashboard'

/** 与引擎的批量校验结果保持一致，正式提交仍可能因并发编辑返回错误。 */
interface ImportResult {
  jobs: number
  triggers: number
  errors: string[]
  imported: boolean
}
defineEmits<{ close: [] }>()
const { busy } = useDashboard()
const text = ref(''),
  loading = ref(false),
  error = ref('')
const preview = ref<ImportResult>()
watch(
  text,
  () => {
    preview.value = undefined
    error.value = ''
  },
  { flush: 'sync' },
)

async function choose(files: File[]) {
  const file = files[0]
  if (!file) return
  text.value = ''
  if (file.size > 10 * 1024 * 1024) {
    error.value = '文件不能超过 10 MB'
    return
  }
  loading.value = true
  try {
    text.value = await file.text()
  } catch {
    error.value = '无法读取文件，请重新选择。'
  } finally {
    loading.value = false
  }
}
function parse() {
  try {
    return JSON.parse(text.value)
  } catch {
    throw new Error('请检查 JSON 格式，或使用任务列表导出的文件。')
  }
}
async function check() {
  const raw = text.value
  loading.value = true
  error.value = ''
  preview.value = undefined
  try {
    const result = await api<ImportResult>('jobs/import-preview', 'POST', parse())
    if (raw === text.value) preview.value = result
  } catch (e) {
    error.value = errorMessage(e)
  } finally {
    loading.value = false
  }
}
async function submit() {
  if (loading.value || !preview.value || preview.value.errors.length)
    throw new Error('请先通过预览校验。')
  const result = await api<ImportResult>('jobs/import', 'POST', parse())
  if (!result.imported) {
    preview.value = result
    throw new Error('未写入任何任务，请检查错误。')
  }
}
</script>
<template>
  <UiDialog
    title="导入任务"
    action="确认导入"
    compact
    :width="760"
    :submit="submit"
    @close="$emit('close')"
  >
    <div class="import-body">
      <div class="es-tools">
        <HysUpload
          :disabled="busy || loading"
          :auto-upload="false"
          :show-toolbar="false"
          :show-file-list="false"
          :multiple="false"
          accept=".json,application/json"
          trigger-label="选择 JSON 文件"
          :locale="{ drag: '选择或拖入 JSON 文件', localHint: '本地读取，点击校验后提交预览' }"
          @select="choose"
        />
        <UiButton
          :icon="FileCheck2"
          :loading="loading"
          :disabled="busy || !text.trim()"
          @click="check"
        >
          校验并预览
        </UiButton>
      </div>
      <UiInput
        v-model="text"
        label="任务 JSON"
        multiline
        :rows="9"
        :disabled="busy || loading"
        placeholder="请粘贴任务包 JSON 或选择文件，每批最多 100 个任务。"
      />
      <p>
        导入后任务与触发器均暂停。导出的 HTTP
        配置已省略请求头和正文，启用前请核对脱敏字段及凭据引用。
      </p>
      <p v-if="error" role="alert">{{ error }}</p>
      <template v-if="preview">
        <strong role="status">
          {{ preview.jobs }} 个任务 · {{ preview.triggers }} 条有效规则 ·
          {{ preview.errors.length ? preview.errors.length + ' 个问题' : '校验通过' }}
        </strong>
        <div v-if="preview.errors.length" role="alert">
          <p v-for="(message, index) in preview.errors" :key="index">{{ message }}</p>
        </div>
      </template>
    </div>
  </UiDialog>
</template>
<style scoped>
.import-body {
  display: grid;
  gap: 12px;
  font-size: 13px;
  line-height: 1.6;
  overflow-wrap: anywhere;
}
p {
  color: var(--secondary);
}
[role='alert'],
[role='alert'] p {
  color: var(--danger);
}
strong {
  color: var(--primary);
}
</style>
