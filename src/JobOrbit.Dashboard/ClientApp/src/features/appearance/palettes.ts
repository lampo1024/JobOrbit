/** 面板的配色名称也是浏览器偏好的稳定标识，颜色值仅来自内置色板。 */
export const palettes = [
  {
    id: 'orbit',
    name: '星轨蓝',
    primary: '#2455ce',
    canvas: '#f7f8fa',
    rail: '#f2f4f7',
  },
  {
    id: 'lagoon',
    name: '深海青',
    primary: '#006f69',
    canvas: '#f6f8f8',
    rail: '#f0f4f4',
  },
  {
    id: 'iris',
    name: '鸢尾紫',
    primary: '#6841bb',
    canvas: '#f8f8fa',
    rail: '#f3f3f6',
  },
  {
    id: 'amber',
    name: '琥珀橙',
    primary: '#aa470e',
    canvas: '#f9f8f6',
    rail: '#f5f4f1',
  },
  {
    id: 'rose',
    name: '蔷薇红',
    primary: '#b32e57',
    canvas: '#faf8f9',
    rail: '#f6f3f4',
  },
  {
    id: 'midnight',
    name: '夜航蓝',
    primary: '#91b6ff',
    canvas: '#141517',
    rail: '#101113',
    surface: '#1b1d21',
  },
  {
    id: 'pine',
    name: '松影青',
    primary: '#71d6b7',
    canvas: '#131716',
    rail: '#0f1312',
    surface: '#1a201e',
  },
] as const

/** 以面板底色区分全局明暗，切换配色时保留既有的偏好标识。 */
export function isDarkPalette(item: (typeof palettes)[number]) {
  return 'surface' in item
}

/** 校验持久化偏好，旧版或被修改的值均使用默认方案。 */
export function resolvePalette(id: string | null) {
  return palettes.find((item) => item.id === id) ?? palettes[0]
}

/** 色板预览与控制台使用同一套变量，所有图表和传送到 body 的浮层会随根元素更新。 */
export function paletteStyle(item: (typeof palettes)[number]) {
  return {
    '--primary': item.primary,
    '--canvas': item.canvas,
    '--rail': item.rail,
    '--surface': 'surface' in item ? item.surface : '#ffffff',
    '--on-primary': isDarkPalette(item) ? item.canvas : '#ffffff',
  }
}
