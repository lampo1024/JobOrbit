import { createApp } from 'vue'
import 'hys-ui/style.css'
import './styles/theme.css'
// 只有内置认证入口带此标记，原有宿主授权的独立面板无需请求登录接口。
if (document.querySelector('meta[name="joborbit-auth"]')) {
  void import('./features/identity/IdentityGate.vue').then(({ default: gate }) =>
    createApp(gate).mount('#app'),
  )
} else {
  void import('./App.vue').then(({ default: app }) => createApp(app).mount('#app'))
}
