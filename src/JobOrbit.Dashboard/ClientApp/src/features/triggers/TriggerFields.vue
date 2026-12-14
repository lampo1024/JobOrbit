<script setup lang="ts">
import { computed, ref } from 'vue'
import { choices } from '../../shared/display'
import { misfirePolicies } from '../../shared/models'
import UiField from '../../shared/components/UiField.vue'
import UiDateTime from '../../shared/components/UiDateTime.vue'
import UiNumber from '../../shared/components/UiNumber.vue'
import UiSelect from '../../shared/components/UiSelect.vue'
import UiInput from '../../shared/components/UiInput.vue'
import { kinds, policies } from './rules'
import CronEditor from './CronEditor.vue'

import UiButton from '../../shared/components/UiButton.vue'
import UiCheck from '../../shared/components/UiCheck.vue'
import { calendarLimits, type TriggerDraft } from './triggerDraft'
const model = defineModel<TriggerDraft>({ required: true })
const expanded = ref(
  !!(
    model.value.endAtUtc ||
    model.value.maxFires ||
    model.value.workdays ||
    model.value.excluded ||
    model.value.open ||
    model.value.cronStart
  ),
)
// 固定延迟不进行多次补偿。
const hasLimit = computed(
  () => misfirePolicies[model.value.misfire] === 'FireLimited' && model.value.kind !== 3,
)
</script>
<template>
  <div class="trigger-fields" :class="{ 'limited-cron': model.kind === 1 && hasLimit }">
    <UiField label="触发器名称">
      <UiInput v-model="model.name" label="触发器名称" :max-length="100" placeholder="可选" />
    </UiField>
    <UiField label="触发类型" required>
      <UiSelect v-model="model.kind" label="触发类型" :options="choices(kinds)" />
    </UiField>
    <UiField label="补偿策略">
      <UiSelect v-model="model.misfire" label="补偿策略" :options="choices(policies)" />
    </UiField>
    <UiField v-if="hasLimit" class="limit" label="最大补偿次数">
      <UiNumber v-model="model.catchUpLimit" label="最大补偿次数" :max="1000" />
    </UiField>
    <CronEditor
      v-if="model.kind === 1"
      v-model="model.cron"
      v-model:time-zone="model.timeZoneId"
      :start-at-utc="model.cronStart"
      :limits="calendarLimits(model)"
    />
    <UiField
      v-if="[0, 2, 3].includes(model.kind)"
      label="开始时间（浏览器本地）"
      :required="model.kind === 0"
      class="start"
    >
      <UiDateTime v-model="model.startAtUtc" />
    </UiField>
    <UiField v-if="[2, 3].includes(model.kind)" class="interval" label="执行间隔（秒）" required>
      <UiNumber v-model="model.intervalSeconds" label="执行间隔" :max="315360000" />
    </UiField>
    <UiField
      v-if="[4, 6].includes(model.kind)"
      :label="model.kind === 6 ? '前置任务标识' : '事件标识'"
      required
    >
      <UiInput
        v-model="model.eventKey"
        :label="model.kind === 6 ? '前置任务标识' : '事件标识'"
        :max-length="128"
      />
    </UiField>
    <template v-if="model.kind === 5">
      <UiField label="自定义规则标识" required>
        <UiInput v-model="model.customKey" label="自定义规则标识" />
      </UiField>
      <UiField label="规则配置 JSON" wide>
        <UiInput
          v-model="model.customConfigJson"
          label="规则配置 JSON"
          multiline
          :rows="3"
          :max-length="65536"
        />
      </UiField>
    </template>
    <UiButton variant="text" @click="expanded = !expanded">
      {{ expanded ? '收起' : '展开' }}生效范围与调度日历
    </UiButton>
    <div v-if="expanded" class="calendar-options">
      <UiField v-if="model.kind === 1" label="生效时间（浏览器本地）">
        <UiDateTime v-model="model.cronStart" />
      </UiField>
      <UiField v-if="model.kind >= 4" label="生效时间（浏览器本地）">
        <UiDateTime v-model="model.startAtUtc" />
      </UiField>
      <UiField label="失效时间（浏览器本地）">
        <UiDateTime label="失效时间" v-model="model.endAtUtc" />
      </UiField>
      <UiField label="触发上限（0 不限）">
        <UiNumber v-model="model.maxFires" label="触发上限" :min="0" :max="2147483647" />
      </UiField>
      <UiField v-if="model.kind !== 1" label="日历时区">
        <UiInput v-model="model.timeZoneId" label="日历时区" />
      </UiField>
      <UiField label="窗口开始">
        <UiInput v-model="model.open" label="窗口开始" placeholder="HH:mm" />
      </UiField>
      <UiField label="窗口结束">
        <UiInput v-model="model.close" label="窗口结束" placeholder="HH:mm" />
      </UiField>
      <UiField label="排除日期">
        <UiInput v-model="model.excluded" label="排除日期" placeholder="YYYY-MM-DD，逗号分隔" />
      </UiField>
      <UiCheck v-model="model.workdays" label="仅工作日">仅工作日（周一至周五）</UiCheck>
      <template v-if="model.workdays">
        <UiField label="法定休息日">
          <UiInput v-model="model.holidays" label="法定休息日" placeholder="YYYY-MM-DD，逗号分隔" />
        </UiField>
        <UiField label="调休补班">
          <UiInput
            v-model="model.extraWorkdays"
            label="调休补班"
            placeholder="YYYY-MM-DD，逗号分隔"
          />
        </UiField>
      </template>
      <small>
        法定休息日和补班需自行维护。窗口含开始、不含结束，可跨午夜。修改规则将重置触发次数。
      </small>
    </div>
  </div>
</template>
<style scoped>
.calendar-options {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
  gap: 12px;
  align-items: end;
  width: 100%;
  padding: 12px;
  border-radius: 10px;
  background: var(--canvas);
}
.calendar-options small {
  grid-column: 1/-1;
  color: var(--secondary);
}
.trigger-fields {
  display: flex;
  align-items: flex-start;
  flex-wrap: wrap;
  gap: 14px 16px;
}
:where(.trigger-fields) :deep(.es-field) {
  flex: 1 1 116px;
  gap: 4px;
}
.trigger-fields .limit {
  flex: 0.75 1 108px;
}
.trigger-fields .start {
  flex: 1.4 1 224px;
}
.trigger-fields :deep(.es-wide) {
  flex: 1 1 100%;
}
@media (max-width: 880px) {
  .trigger-fields {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 10px 12px;
  }
  .limit,
  .trigger-fields > :last-child:not(.interval) {
    grid-column: 1/-1;
  }
}
@media (max-width: 560px) {
  .limited-cron .limit,
  .limited-cron :deep(.zone-field) {
    grid-column: auto;
  }
  .start,
  .interval {
    grid-column: 1/-1;
  }
}
</style>
