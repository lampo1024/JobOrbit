<script setup lang="ts">
import { computed, ref } from 'vue'
import { ShieldCheck } from '@lucide/vue'
import type { HttpRequestReport } from '../../shared/models'
import UiTabs from '../../shared/components/UiTabs.vue'
const props = defineProps<{ request: HttpRequestReport; attempt?: number }>()
const tab = ref(props.request.body ? 'body' : 'headers')
const headers = computed(() => Object.entries(props.request.headers))
const tabs = computed(() => [
  { value: 'headers', label: '请求头 · ' + headers.value.length },
  { value: 'body', label: '请求体' },
])
</script>
<template>
  <section class="request" aria-label="实际 HTTP 请求">
    <header>
      <strong>HTTP 请求</strong>
      <small v-if="attempt">第 {{ attempt }} 次尝试</small>
      <small class="privacy">
        <ShieldCheck :size="14" aria-hidden="true" />
        敏感字段已脱敏
      </small>
    </header>
    <div class="address">
      <strong>{{ request.method }}</strong>
      <code>{{ request.url }}</code>
    </div>
    <p v-if="request.urlTruncated">地址过长，已截断。</p>
    <UiTabs v-model="tab" :items="tabs" label="请求内容">
      <template #headers>
        <dl v-if="headers.length" class="values">
          <template v-for="[name, value] in headers" :key="name">
            <dt>{{ name }}</dt>
            <dd>{{ value }}</dd>
          </template>
        </dl>
        <p v-else>没有请求头</p>
        <p v-if="request.headersTruncated">请求头较长，仅展示已保存的部分。</p>
      </template>
      <template #body>
        <template v-if="request.body">
          <small>{{ request.contentType }}</small>
          <pre tabindex="0">{{ request.body }}</pre>
          <p v-if="request.bodyTruncated">正文过长，已截断。</p>
        </template>
        <p v-else>本次没有发送请求体</p>
      </template>
    </UiTabs>
  </section>
</template>
<style scoped>
.request {
  margin: 12px 0;
  font-size: 13px;
  min-width: 0;
  border: 1px solid var(--line);
  border-radius: 12px;
  padding: 12px 14px;
  overflow-wrap: anywhere;
}
header,
.address,
.privacy {
  display: flex;
  gap: 9px;
  align-items: center;
}
header {
  flex-wrap: wrap;
}
.privacy {
  margin-left: auto;
  gap: 4px;
}
p,
small {
  color: var(--secondary);
  font-size: 12px;
}
.address {
  align-items: baseline;
  margin: 10px 0 4px;
  background: var(--canvas);
  padding: 9px 10px;
  border-radius: 8px;
  line-height: 1.6;
}
.address strong {
  color: var(--primary);
  font-size: 12px;
}
.values,
pre,
code {
  font-size: 12px;
  max-height: 210px;
  overflow: auto;
  white-space: pre-wrap;
  margin: 0;
  line-height: 1.65;
  user-select: text;
  scrollbar-width: thin;
}
pre {
  margin-top: 6px;
  padding: 10px 12px;
  background: var(--canvas);
  border-radius: 8px;
}
.values {
  display: grid;
  grid-template-columns: minmax(85px, 36%) minmax(0, 1fr);
  gap: 8px 14px;
}
dt {
  color: var(--secondary);
}
dd {
  margin: 0;
  font-family: monospace;
}
.request :deep(.es-tabs) {
  min-width: 0;
}
@media (max-width: 540px) {
  .request {
    padding: 10px;
  }
  .values {
    grid-template-columns: minmax(0, 1fr);
    gap: 3px;
  }
  .values dd {
    margin-bottom: 6px;
  }
}
</style>
