/** 只接收服务端返回的展示字段，角色变更沿用列表读取时的版本。 */
export type User = {
  id: string
  username: string
  role: string
  roleLabel: string
  enabled: boolean
  isOwner: boolean
  version: number
  createdAtUtc: string | null
}

/** 权限说明和可分配范围与后端同源，首次安装账号不出现在角色选项中。 */
export type Role = { key: string; label: string; description: string; assignable: boolean }
export type Directory = { users: User[]; roles: Role[]; limit: number }
export type Editor = { action: 'create' } | { action: 'role' | 'password'; user: User }
