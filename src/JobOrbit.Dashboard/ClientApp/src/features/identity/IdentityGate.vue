<script setup lang="ts">
import {
  defineAsyncComponent,
  computed,
  nextTick,
  onBeforeUnmount,
  onMounted,
  provide,
  ref,
  shallowRef,
} from 'vue'
import {
  UserRound,
  LockKeyhole,
  ShieldCheck,
  ArrowRight,
  Rocket,
  RotateCw,
  LogOut,
  Database,
  Workflow,
  Cpu,
  CircleCheck,
  LoaderCircle,
  TriangleAlert,
  ChevronDown,
  Radio,
  Orbit,
} from '@lucide/vue'
import { HysInput } from 'hys-ui'
import { version } from '../../../package.json'
import OrbitSky from '../../shared/components/OrbitSky.vue'
import BrandMark from '../../layout/BrandMark.vue'
import UiButton from '../../shared/components/UiButton.vue'
import UiDialog from '../../shared/components/UiDialog.vue'
import UiTooltipHost from '../../shared/components/UiTooltipHost.vue'
import { clock } from '../../shared/display'
import { authRequest, identityKey, type IdentityState, type Step } from './identity'
import { createPlayback } from './playback'
import OrbitDisplay from './OrbitDisplay.vue'
import SpaceBackdrop from './SpaceBackdrop.vue'
import SetupSamples from './SetupSamples.vue'

// 验证身份并完成初始化后才加载工作区，登录页不提前解析表格与图表。
const App = defineAsyncComponent(() => import('../../App.vue'))
const view = ref<'loading' | 'login' | 'setup' | 'dashboard'>('loading')
const username = ref(''),
  password = ref(''),
  logoutOpen = ref(false)
const error = ref(''),
  busy = ref(false),
  expanded = ref(false),
  online = ref(false)
const state = shallowRef<IdentityState>()
// 内嵌页首帧即使用宿主配色。独立开发入口在防伪握手时取得同一配置。
const setupTheme = document.querySelector<HTMLMetaElement>(
  'meta[name="joborbit-setup-theme"]',
)?.content
const light = computed(() => (state.value?.setupTheme ?? setupTheme) === 'Light')
const steps = shallowRef<Step[]>([])
let stream: EventSource | undefined
const latest = shallowRef<Step>()
const playback = createPlayback((step) => (latest.value = step))
const reduced = window.matchMedia('(prefers-reduced-motion: reduce)')
const live = computed(() => steps.value.at(-1))
const catchingUp = computed(() => live.value && live.value !== latest.value)
const schema = computed(() =>
  steps.value
    .slice(0, latest.value?.id ?? 0)
    .reverse()
    .find((step) => step.targetVersion != null),
)
const phase = computed(() => latest.value?.state ?? state.value?.state)
const percent = computed(() => latest.value?.percent ?? 0)
const failed = computed(() => phase.value === 'failed' || phase.value === 'retry')
const complete = computed(() => phase.value === 'ready')
const setup = computed(() => view.value === 'setup')
const includeSamples = ref(false)
const sampleKeys = ref<string[]>([])
const choosingSamples = computed(() => phase.value === 'pending' && includeSamples.value)
const stages = [
  { icon: ShieldCheck, label: '管理员身份验证', to: 0 },
  { icon: Database, label: '存储连接与结构检查', to: 76 },
  { icon: Workflow, label: '恢复任务与调度规则', to: 92 },
  { icon: Cpu, label: '启动调度引擎', to: 100 },
]
const stageIndex = computed(() => stages.findIndex((s) => s.to > percent.value))
const title = computed(() =>
  !setup.value
    ? '管理员登录'
    : failed.value
      ? '初始化暂未完成'
      : complete.value
        ? '系统已就绪'
        : '初始化 JobOrbit',
)
const subtitle = computed(() =>
  !setup.value
    ? '使用 JobOrbit 独立管理员账号登录。'
    : failed.value
      ? '已保留完成的步骤，可在下方查看详情。'
      : complete.value
        ? '调度服务已上线，可以进入管理控制台。'
        : phase.value === 'running'
          ? latest.value?.message
          : '首次运行需要准备存储并加载任务配置。',
)

function revoked() {
  stream?.close()
  window.location.reload()
}
function subscribe() {
  stream?.close()
  online.value = false
  const events = new EventSource(new URL('auth/progress', document.baseURI))
  stream = events
  events.addEventListener('progress', (e) => {
    // 首连、断线重连或人工重试从 1 开始，其余消息仅追加新的记录。
    const batch: Step[] = JSON.parse(e.data)
    const replay = batch[0]?.id === 1 && batch[0]?.state === 'pending' && batch.length > 1
    steps.value = batch[0]?.id === 1 ? batch : [...steps.value, ...batch]
    playback.receive(batch, replay || reduced.matches || document.hidden)
    online.value = true
    if (live.value?.state === 'ready' || live.value?.state === 'failed') events.close()
  })
  events.addEventListener('revoked', revoked)
  events.onerror = () => {
    online.value = false
    if (events.readyState === EventSource.CLOSED)
      error.value = '进度连接已关闭，请刷新以重新验证登录状态。'
  }
}
async function synchronize() {
  state.value = await authRequest('state')
  const session = state.value!
  username.value = session.username ?? ''
  if (session.state === 'login') view.value = 'login'
  else if (session.state === 'ready') view.value = 'dashboard'
  else {
    view.value = 'setup'
    subscribe()
  }
}
async function run(action: () => Promise<void>) {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    await action()
  } catch (e) {
    error.value = e instanceof Error ? e.message : '请求未完成，请重试。'
  } finally {
    busy.value = false
  }
}
function signIn() {
  void run(async () => {
    if (!username.value.trim() || !password.value) throw new Error('请输入账号和密码。')
    try {
      await authRequest('login', state.value, {
        username: username.value.trim(),
        password: password.value,
      })
    } finally {
      password.value = ''
    }
    await synchronize()
  })
}
function logout() {
  if (!busy.value) logoutOpen.value = true
}
async function signOut() {
  await authRequest('logout', state.value)
  // 用户已确认放弃草稿，先卸载工作区的离开提示，避免浏览器再次询问。
  view.value = 'loading'
  await nextTick()
  revoked()
}
async function changePassword(current: string, next: string) {
  await authRequest('password', state.value, { password: current, newPassword: next })
}
function begin() {
  if (complete.value) {
    view.value = 'dashboard'
    return
  }
  void run(async () => {
    // 重试不提交新选择，由服务端沿用首次确认的清单。
    await authRequest(
      'initialize',
      state.value,
      phase.value === 'pending' ? { sampleKeys: includeSamples.value ? sampleKeys.value : [] } : {},
    )
  })
}
provide(identityKey, {
  get username() {
    return username.value
  },
  logout,
  changePassword,
})
function skipIfHidden() {
  if (document.hidden || reduced.matches) playback.skip()
}
onMounted(() => {
  document.addEventListener('visibilitychange', skipIfHidden)
  reduced.addEventListener('change', skipIfHidden)
  void run(synchronize)
})
onBeforeUnmount(() => {
  playback.stop()
  document.removeEventListener('visibilitychange', skipIfHidden)
  reduced.removeEventListener('change', skipIfHidden)
  stream?.close()
})
</script>
<template>
  <App v-if="view === 'dashboard'" />
  <div
    v-else
    class="orbit-shell"
    :class="{ install: setup, preparing: setup && phase === 'pending', light }"
  >
    <SpaceBackdrop :key="String(light)" :light="light" />
    <header class="orbit-nav">
      <div class="orbit-logo">
        <BrandMark />
        JobOrbit
      </div>
      <div class="orbit-meta">
        <span v-if="setup" class="account">
          <UserRound :size="15" />
          {{ username }}
        </span>
        <UiButton v-if="setup" variant="quiet" label="退出登录" :icon="LogOut" @click="logout" />
        <span v-else class="product">JOBORBIT &nbsp; / &nbsp; {{ version }}</span>
      </div>
    </header>
    <main class="gate">
      <section class="orbit-stage">
        <OrbitDisplay :percent="percent" :setup="setup" :failed="failed" :light="light" />
        <div class="orbit-title">
          <h1>
            {{
              setup
                ? complete
                  ? '调度引擎已上线'
                  : failed
                    ? '等待恢复'
                    : phase === 'running'
                      ? '正在初始化'
                      : '准备就绪'
                : 'JobOrbit'
            }}
          </h1>
          <p>
            {{
              setup
                ? phase === 'running'
                  ? stages[stageIndex]?.label
                  : latest?.message || '正在连接进度流'
                : '任务调度管理中心'
            }}
          </p>
        </div>
      </section>
      <section class="glass" :class="{ 'is-setup': setup }">
        <div class="flight" aria-hidden="true"><OrbitSky /></div>
        <template v-if="view === 'loading'">
          <p>{{ error || '正在连接 JobOrbit…' }}</p>
          <UiButton v-if="error" @click="run(synchronize)">重新连接</UiButton>
        </template>
        <template v-else>
          <div class="eyebrow">
            <span />
            {{ setup ? '系统初始化' : '管理控制台' }}
          </div>
          <h2>{{ title }}</h2>
          <p class="sub" :class="{ 'live-caption': phase === 'running' }" aria-live="polite">
            <span :key="latest?.id">{{ subtitle }}</span>
          </p>
          <div v-if="!setup" class="credentials" @keydown.enter.prevent="signIn">
            <label>
              管理员账号
              <HysInput
                v-model="username"
                class="auth-field"
                aria-label="管理员账号"
                placeholder="请输入管理员账号"
                autocomplete="username"
                :maxlength="100"
              >
                <template #prefix><UserRound :size="18" /></template>
              </HysInput>
            </label>
            <label>
              登录密码
              <HysInput
                v-model="password"
                class="auth-field"
                type="password"
                show-password
                aria-label="登录密码"
                autocomplete="current-password"
                placeholder="请输入当前密码"
                :maxlength="256"
              >
                <template #prefix><LockKeyhole :size="18" /></template>
              </HysInput>
            </label>
          </div>
          <SetupSamples
            v-if="setup && phase === 'pending' && state?.samples?.length"
            v-model="sampleKeys"
            v-model:enabled="includeSamples"
            :options="state.samples"
            :busy="busy"
          />
          <div v-if="setup && !choosingSamples" class="setup-steps">
            <div
              class="track"
              role="progressbar"
              aria-label="初始化进度"
              aria-valuemin="0"
              aria-valuemax="100"
              :aria-valuenow="percent"
            >
              <i :style="{ transform: 'scaleX(' + percent / 100 + ')' }" />
            </div>
            <div
              v-for="(s, i) in stages"
              :key="s.label"
              class="stage"
              :style="{ '--n': i }"
              :class="{
                done: percent >= s.to,
                current: stageIndex === i,
                problem: failed && stageIndex === i,
              }"
            >
              <span class="stage-icon"><component :is="s.icon" :size="18" /></span>
              <span class="stage-label">
                {{ s.label }}
                <small v-if="i === 1 && schema">
                  MySQL 结构版本 · {{ schema.schemaVersion }} / {{ schema.targetVersion }}
                </small>
              </span>
              <span v-if="percent >= s.to" class="step-mark">
                <CircleCheck :size="15" />
                已完成
              </span>
              <span v-else-if="stageIndex === i && failed" class="step-mark">
                <TriangleAlert :size="15" />
                失败
              </span>
              <span v-else-if="stageIndex === i && phase === 'running'" class="step-mark">
                <LoaderCircle class="spin" :size="16" />
                进行中
              </span>
              <span v-else class="step-mark">等待中</span>
            </div>
            <div class="record-tools">
              <UiButton
                class="log-toggle"
                variant="quiet"
                :icon="ChevronDown"
                :aria-expanded="expanded"
                @click="expanded = !expanded"
              >
                {{ expanded ? '收起' : '查看' }}初始化记录 · {{ steps.length }}
              </UiButton>
              <UiButton v-if="catchingUp" class="skip" variant="quiet" @click="playback.skip">
                跳过动画
              </UiButton>
            </div>
            <div v-if="expanded" class="journal" aria-live="polite">
              <div v-for="step in [...steps].reverse()" :key="step.id">
                <time>{{ clock(new Date(step.atUtc)) }}</time>
                {{ step.message }}
              </div>
            </div>
            <p v-if="failed" class="form-error" role="alert">{{ latest?.message }}</p>
            <p v-if="!online && !error" class="sub">正在连接进度流…</p>
          </div>
          <p v-if="error" class="form-error" role="alert">{{ error }}</p>
          <UiButton
            v-if="!setup"
            class="launch"
            variant="primary"
            :loading="busy"
            :disabled="busy"
            @click="signIn"
          >
            登 录
            <ArrowRight :size="18" />
          </UiButton>
          <UiButton
            v-else-if="phase !== 'failed'"
            class="launch"
            variant="primary"
            :loading="busy || phase === 'running'"
            :disabled="
              !online || busy || phase === 'running' || (choosingSamples && !sampleKeys.length)
            "
            :icon="complete ? ArrowRight : failed ? RotateCw : Rocket"
            @click="begin"
          >
            {{
              complete
                ? '进入控制台'
                : failed
                  ? '重试初始化'
                  : phase === 'running'
                    ? '正在初始化'
                    : choosingSamples && sampleKeys.length
                      ? `开始初始化 · 含 ${sampleKeys.length} 个示例`
                      : '开始初始化'
            }}
          </UiButton>
          <div class="trust">
            <component :is="setup ? Radio : ShieldCheck" :size="15" />
            {{
              setup
                ? complete
                  ? '初始化完成，后续启动将自动恢复'
                  : live?.state === 'ready'
                    ? '服务已就绪，正在展示初始化过程'
                    : '进度由调度服务实时推送'
                : 'JobOrbit 内置身份认证'
            }}
          </div>
        </template>
      </section>
    </main>
    <footer class="orbit-footer">
      <span>
        <Orbit :size="14" />
        {{ setup ? '系统初始化' : '管理员入口' }}
      </span>
      <span class="footer-lines"></span>
      <span>任务调度管理系统</span>
    </footer>
    <UiTooltipHost />
  </div>
  <UiDialog
    v-if="logoutOpen"
    standalone
    title="退出登录"
    action="确认退出"
    danger
    :width="430"
    :submit="signOut"
    @close="logoutOpen = false"
  >
    <div class="logout-message">
      确定退出当前账号「
      <bdi>{{ username }}</bdi>
      」吗？{{
        setup ? '重新登录后可查看初始化进度。' : '未保存的修改将丢失，已调度的任务会继续运行。'
      }}
    </div>
  </UiDialog>
</template>
<style scoped>
.logout-message {
  line-height: 1.7;
  overflow-wrap: anywhere;
}
</style>
<style scoped src="./identity.css"></style>
<style scoped src="./light.css"></style>
