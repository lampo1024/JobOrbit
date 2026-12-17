<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Plus, X } from '@lucide/vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import UiField from '../../shared/components/UiField.vue'
import UiInput from '../../shared/components/UiInput.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import { api } from '../../shared/api'
import { errorMessage } from '../../shared/display'
import UiNumber from '../../shared/components/UiNumber.vue'
import { useDashboard } from '../../shared/dashboard'
import { requestUrl, httpPayload, contentTypes, httpMethods, type HttpDraft } from './httpJob'

const draft = defineModel<HttpDraft>({ required: true })
const props = defineProps<{ origins: string[]; jobKey: string; singleAttempt?: boolean }>()
const advanced = ref(!!draft.value.successPath || draft.value.timeZoneId !== 'Asia/Shanghai')
const { can, access } = useDashboard()
const preview = ref('')
const authTypes = [
  { label: '无认证', value: '' },
  { label: 'Basic', value: 'Basic' },
  { label: 'Bearer', value: 'Bearer' },
  { label: 'API Key · 请求头', value: 'ApiKeyHeader' },
  { label: 'API Key · Query', value: 'ApiKeyQuery' },
]
const awaiting = ref(false),
  testing = ref(false),
  note = ref(''),
  failed = ref(false)
// 编辑期间返回的旧结果与当前草稿不再对应，避免误把上次响应当作本次校验。
let revision = 0
watch(
  [draft, () => props.jobKey],
  () => {
    preview.value = ''
    revision++
    awaiting.value = false
    note.value = ''
  },
  { deep: true },
)
async function testRequest() {
  const id = revision
  testing.value = true
  awaiting.value = false
  note.value = ''
  try {
    const payloadJson = httpPayload(draft.value, props.origins)
    const result = await api<{
      statusCode: number
      success: boolean
      durationMs: number
      preview?: string
      message: string
    }>('http/test', 'POST', { key: props.jobKey || 'preview', payloadJson })
    if (id !== revision) return
    preview.value = result.preview ?? ''
    failed.value = !result.success
    note.value = [
      result.success ? '测试通过' : '测试失败',
      result.statusCode ? 'HTTP ' + result.statusCode : '未收到响应',
      result.durationMs + ' ms',
      result.message,
    ].join(' · ')
  } catch (e) {
    if (id === revision) {
      failed.value = true
      note.value = errorMessage(e)
    }
  } finally {
    testing.value = false
  }
}
const methods = httpMethods.map((value) => ({ value, label: value }))
const hasBody = computed(() => !['GET', 'HEAD'].includes(draft.value.method))
</script>
<template>
  <div class="http-fields">
    <div class="endpoint" :class="{ 'with-body': hasBody }">
      <UiField label="请求方法" required>
        <UiSelect v-model="draft.method" label="请求方法" :options="methods" />
      </UiField>
      <UiField label="请求地址" required>
        <UiInput v-model="draft.url" label="请求地址" :placeholder="origins[0] + '/api/tasks'" />
      </UiField>
      <UiField v-if="hasBody" label="请求体格式">
        <UiSelect v-model="draft.contentType" label="请求体格式" :options="contentTypes" />
      </UiField>
    </div>
    <div class="headers">
      <UiButton variant="text" :icon="Plus" @click="draft.query.push({ name: '', value: '' })">
        添加 Query 参数
      </UiButton>
      <p>允许的服务地址　{{ origins.join('、') }}</p>
      <UiButton variant="text" :icon="Plus" @click="draft.headers.push({ name: '', value: '' })">
        添加请求头
      </UiButton>
    </div>
    <div v-for="(q, i) in draft.query" :key="'q' + i" class="header-row">
      <UiInput v-model="q.name" label="Query 名称" placeholder="参数名" />
      <UiInput v-model="q.value" label="Query 值" placeholder="值或变量" />
      <UiButton
        :icon="X"
        variant="quiet"
        label="移除 Query 参数"
        @click="draft.query.splice(i, 1)"
      />
    </div>
    <p v-if="draft.query.length">保存地址　{{ requestUrl(draft) }}</p>
    <div v-for="(header, index) in draft.headers" :key="index" class="header-row">
      <UiInput
        v-model="header.name"
        :label="'请求头名称 ' + (index + 1)"
        placeholder="名称，如 Accept"
      />
      <UiInput
        v-model="header.value"
        :label="'请求头值 ' + (index + 1)"
        placeholder="值，如 application/json"
      />
      <UiButton
        :icon="X"
        variant="quiet"
        :label="'移除请求头 ' + (index + 1)"
        @click="draft.headers.splice(index, 1)"
      />
    </div>
    <UiField v-if="hasBody" label="请求体">
      <UiInput
        v-model="draft.body"
        label="请求体"
        multiline
        :rows="3"
        placeholder="可选，按所选格式填写内容"
        :max-length="65536"
      />
    </UiField>
    <div class="headers">
      <UiButton variant="text" @click="advanced = !advanced">
        {{
          advanced
            ? '收起高级配置'
            : singleAttempt
              ? '认证、超时与业务校验'
              : '认证、重试与业务校验'
        }}
      </UiButton>
      <UiButton
        v-if="!singleAttempt && !awaiting && can('execute') && access?.global"
        :loading="testing"
        @click="awaiting = true"
      >
        测试请求
      </UiButton>
    </div>
    <template v-if="advanced">
      <div class="conditions">
        <UiField label="响应字段路径">
          <UiInput
            v-model="draft.successPath"
            label="响应字段路径"
            placeholder="例如 data.code"
            :max-length="200"
          />
        </UiField>
        <UiField label="期望值">
          <UiInput
            v-model="draft.successValue"
            label="期望值"
            placeholder="例如 0"
            :max-length="500"
          />
        </UiField>
        <UiField label="变量时区">
          <UiInput v-model="draft.timeZoneId" label="变量时区" placeholder="Asia/Shanghai" />
        </UiField>
      </div>
      <div class="conditions">
        <UiField label="身份认证">
          <UiSelect v-model="draft.authType" label="身份认证" :options="authTypes" />
        </UiField>
        <UiField v-if="draft.authType" label="宿主凭据引用">
          <UiInput v-model="draft.credential" label="凭据名称" placeholder="只填引用名" />
        </UiField>
        <UiField label="请求超时（秒，0 沿用任务）">
          <UiNumber v-model="draft.requestTimeoutSeconds" label="请求超时" :min="0" :max="86400" />
        </UiField>
        <UiField label="成功状态码">
          <UiInput v-model="draft.successStatus" label="成功状态码" placeholder="默认 2xx" />
        </UiField>
        <UiField v-if="!singleAttempt" label="重试状态码">
          <UiInput
            v-model="draft.retryStatuses"
            label="重试状态码"
            placeholder="留空全部，或 429,503"
          />
        </UiField>
      </div>
      <div v-if="!singleAttempt" class="conditions">
        <UiCheck v-model="draft.retryNetwork" label="网络异常重试">网络异常重试</UiCheck>
        <UiCheck v-model="draft.retryTimeout" label="请求超时重试">请求超时重试</UiCheck>
        <UiCheck v-model="draft.retryBusiness" label="业务失败重试">业务失败重试</UiCheck>
      </div>
      <p>
        <template v-if="!singleAttempt">重试状态码填 none 可关闭按状态码重试。</template>
        凭据由宿主绑定到任务和指定目标，使用凭据时不记录或预览响应正文。
      </p>
      <p>默认 HTTP 2xx 即成功。指定路径后，JSON 响应字段还需与期望值一致。</p>
      <p>
        地址、请求头值和请求体支持
        ${today}、${yesterday}、${scheduledTime}、${jobKey}、${jobId}、${executionId}。日期按计划时间计算。
      </p>
    </template>
    <div v-if="awaiting" class="headers">
      <p>将立即发出真实请求，可能改变目标服务的数据。测试不会保存任务。</p>
      <UiButton variant="text" @click="awaiting = false">取消测试</UiButton>
      <UiButton variant="primary" @click="testRequest">确认发送</UiButton>
    </div>
    <pre v-if="preview" class="preview">{{ preview }}</pre>
    <p v-if="note" role="status" class="response" :class="{ failed }">{{ note }}</p>
    <div class="headers">
      <UiCheck v-model="draft.saveResponse" label="记录响应正文">记录响应正文</UiCheck>
      <p>
        {{
          draft.saveResponse
            ? '正文保存在执行详情中，含敏感数据时请关闭。'
            : '只记录状态码、耗时及业务判定。'
        }}请勿在配置中填写明文密钥。
      </p>
    </div>
  </div>
</template>
<style scoped>
.preview {
  max-height: 180px;
  overflow: auto;
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  padding: 12px;
  background: var(--canvas);
  font-size: 12px;
}
.conditions {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(160px, 1fr));
  gap: 10px;
}
.response {
  padding: 10px;
  background: var(--canvas);
  color: var(--text);
  border-radius: 8px;
}
.response.failed {
  color: var(--danger);
}
.http-fields {
  min-width: 0;
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: 8px;
  font-size: 13px;
}
.http-fields :deep(.es-field) {
  gap: 4px;
}
.headers {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 4px 12px;
  flex-wrap: wrap;
  margin-block: -3px;
}
.endpoint,
.header-row {
  display: grid;
  gap: 12px;
  grid-template-columns: 136px minmax(0, 1fr);
}
.endpoint.with-body {
  grid-template-columns: 136px minmax(0, 1fr) 176px;
}
.header-row {
  grid-template-columns: minmax(0, 2fr) minmax(0, 3fr) auto;
}
p {
  color: var(--secondary);
  font-size: 12px;
  overflow-wrap: anywhere;
}
@media (max-width: 670px) {
  .endpoint,
  .endpoint.with-body {
    gap: 10px;
    grid-template-columns: minmax(96px, 1fr) minmax(0, 1.4fr);
  }
  .endpoint.with-body > :nth-child(2) {
    grid-column: 1/-1;
    grid-row: 2;
  }
  .endpoint:not(.with-body) {
    grid-template-columns: 98px minmax(0, 1fr);
  }
  .header-row {
    gap: 6px;
    grid-template-columns: minmax(0, 1fr) auto;
  }
  .header-row .es-button {
    grid-column: 2;
    grid-row: 1 / span 2;
    align-self: center;
  }
}
</style>
