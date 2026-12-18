<script setup lang="ts">
import { computed, inject, ref } from 'vue'
import { ChevronDown, KeyRound, LogOut, RefreshCw } from '@lucide/vue'
import { useDashboard } from '../shared/dashboard'
import UiActionMenu from '../shared/components/UiActionMenu.vue'
import UiButton from '../shared/components/UiButton.vue'
import PaletteSwitcher from '../features/appearance/PaletteSwitcher.vue'
import { identityKey } from '../features/identity/identity'
import PasswordDialog from '../features/identity/PasswordDialog.vue'

const { session, readOnly, connection, updated, busy, refreshingTable, refresh } = useDashboard()
const identity = inject(identityKey, null)
const passwordOpen = ref(false)
const accountOpen = ref(false)
const states = {
  connecting: '连接中',
  live: '实时更新',
  retrying: '正在重连',
  closed: '推送已断开',
  revoked: '权限已变更',
}
const status = computed(() => states[connection.value])
const statusHint = computed(() =>
  updated.value ? status.value + ' · 上次更新 ' + updated.value : status.value,
)
// 仅内置身份提供账号操作，宿主认证模式继续使用宿主自己的账号入口。
const initial = computed(() => Array.from(identity?.username.trim() || 'J')[0].toUpperCase())
const accountItems = [
  { label: '修改密码', value: 'password', icon: KeyRound },
  { label: '退出登录', value: 'logout', icon: LogOut, danger: true },
]
function selectAccountAction(action: string) {
  if (action === 'password') passwordOpen.value = true
  if (action === 'logout') identity?.logout()
}
</script>

<template>
  <div class="toolbar">
    <span v-if="session && readOnly" class="es-tag">只读</span>
    <span class="connection" :class="connection" :data-es-tooltip="statusHint">
      <span class="dot" aria-hidden="true" />
      <span class="status" role="status">{{ status }}</span>
      <time v-if="updated && connection === 'live'" :datetime="updated">{{ updated }}</time>
    </span>
    <div class="actions" role="group" aria-label="面板工具">
      <UiButton
        class="es-toolbar-icon"
        variant="quiet"
        :icon="RefreshCw"
        :disabled="busy"
        :loading="busy && !refreshingTable"
        label="刷新数据"
        @click="refresh"
      />
      <PaletteSwitcher />
    </div>
    <div v-if="identity" class="account">
      <UiActionMenu
        v-model:open="accountOpen"
        :items="accountItems"
        label="账号操作"
        @select="selectAccountAction"
      >
        <UiButton
          class="profile"
          variant="quiet"
          :label="identity.username + ' · 账号菜单'"
          aria-haspopup="menu"
          :aria-expanded="accountOpen"
        >
          <span class="avatar" aria-hidden="true">{{ initial }}</span>
          <span class="account-text">
            <bdi>{{ identity.username }}</bdi>
            <small>超级管理员</small>
          </span>
          <ChevronDown class="chevron" :size="15" aria-hidden="true" />
        </UiButton>
      </UiActionMenu>
      <PasswordDialog v-if="passwordOpen" :identity="identity" @close="passwordOpen = false" />
    </div>
  </div>
</template>

<style scoped>
.toolbar,
.connection,
.actions,
.account {
  display: flex;
  align-items: center;
  flex: none;
}
.toolbar {
  gap: 16px;
  white-space: nowrap;
}
.connection {
  --indicator: var(--warning);
  gap: 8px;
  height: 30px;
  padding: 0 3px;
  border-radius: 9px;
  color: var(--indicator);
  background: transparent;
  font-size: 12px;
  font-weight: 500;
}
.connection.live {
  --indicator: var(--green);
}
.connection.closed,
.connection.revoked {
  --indicator: var(--danger);
}
.dot {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: currentColor;
  box-shadow: 0 0 0 3px color-mix(in srgb, currentColor 11%, transparent);
}
.live .dot {
  color: #0bb082;
}
time {
  border-left: 1px solid #087a6130;
  padding-left: 9px;
  line-height: 13px;
  font-variant-numeric: tabular-nums;
}
.actions {
  gap: 7px;
}
.account::before {
  content: '';
  height: 24px;
  width: 1px;
  margin-right: 11px;
  background: var(--line);
}
.account .profile {
  display: flex;
  align-items: center;
  gap: 10px;
  height: 46px;
  padding: 0 6px;
  margin-right: -6px;
  border-radius: 11px;
  color: var(--text);
}
.profile[aria-expanded='true'] {
  background: var(--tint);
}
.avatar {
  display: grid;
  place-items: center;
  width: 34px;
  height: 34px;
  flex: none;
  border-radius: 12px;
  background: linear-gradient(140deg, var(--primary) 15%, var(--accent));
  color: var(--on-primary);
  font-size: 15px;
  font-weight: 650;
  box-shadow:
    inset 0 1px 2px #ffffff36,
    0 2px 5px color-mix(in srgb, var(--primary) 15%, transparent);
}
.account-text {
  display: grid;
  text-align: left;
  gap: 2px;
  line-height: 16px;
}
bdi {
  font-weight: 650;
  font-size: 14px;
  max-width: 112px;
  text-overflow: ellipsis;
  overflow: hidden;
}
small {
  font-size: 11px;
  color: var(--muted);
  line-height: 14px;
  font-weight: 400;
}
.chevron {
  color: var(--muted);
  transition: transform 0.18s ease;
}
.profile[aria-expanded='true'] .chevron {
  color: var(--primary);
  transform: rotate(180deg);
}
@media (max-width: 1100px) {
  .toolbar {
    gap: 12px;
  }
  time {
    display: none;
  }
}
@media (max-width: 1000px) {
  .account-text {
    display: none;
  }
  .account .profile {
    gap: 4px;
  }
  .account::before {
    margin-right: 6px;
  }
}
@media (max-width: 540px) {
  .toolbar {
    gap: 9px;
  }
  .actions {
    gap: 5px;
  }
  .account::before {
    margin-right: 3px;
  }
  .chevron {
    display: none;
  }
  .connection {
    background: transparent;
    padding: 0 3px;
  }
  .status {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
  }
}
@media (prefers-reduced-motion: no-preference) {
  .live .dot {
    position: relative;
  }
  .live .dot::before {
    content: '';
    position: absolute;
    inset: -3px;
    border: 1px solid currentColor;
    border-radius: 50%;
    animation: signal 1.3s var(--ease) 2 both;
  }
  @keyframes signal {
    0% {
      opacity: 0.8;
      transform: scale(0.6);
    }
    100% {
      opacity: 0;
      transform: scale(1.6);
    }
  }
}
@media (max-width: 380px) {
  .toolbar {
    gap: 4px;
  }
  .actions {
    gap: 1px;
  }
  .account::before {
    display: none;
  }
}
</style>
