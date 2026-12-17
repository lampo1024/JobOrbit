/** 面板的配色名称也是浏览器偏好的稳定标识，颜色值仅来自内置色板。 */
export const palettes = [
  {
    id: 'orbit',
    name: '星轨蓝',
    primary: '#315ff4',
    accent: '#7955de',
    sky: '#169edc',
    canvas: '#f4f6fb',
    rail: '#ffffff',
  },
  {
    id: 'lagoon',
    name: '深海青',
    primary: '#007b76',
    accent: '#3865c0',
    sky: '#0db599',
    canvas: '#f0f7f7',
    rail: '#10343d',
  },
  {
    id: 'iris',
    name: '鸢尾紫',
    primary: '#7041ce',
    accent: '#cc498a',
    sky: '#8474ef',
    canvas: '#f6f4fb',
    rail: '#fbf9ff',
  },
  {
    id: 'amber',
    name: '琥珀橙',
    primary: '#b74b0f',
    accent: '#874596',
    sky: '#ed952c',
    canvas: '#faf6f1',
    rail: '#342827',
  },
  {
    id: 'rose',
    name: '蔷薇红',
    primary: '#bd345f',
    accent: '#7654c6',
    sky: '#eb7388',
    canvas: '#fbf4f7',
    rail: '#fffafb',
  },
  {
    id: 'midnight',
    name: '夜航蓝',
    primary: '#8ab8ff',
    accent: '#b29aff',
    sky: '#54d1ee',
    canvas: '#0b1220',
    rail: '#101b30',
    surface: '#152238',
  },
  {
    id: 'pine',
    name: '松影青',
    primary: '#60dfbd',
    accent: '#eab875',
    sky: '#69c8e8',
    canvas: '#0b1415',
    rail: '#10201f',
    surface: '#162726',
  },
] as const

/** 深色侧栏也可搭配浅色内容区，以面板底色区分全局明暗。 */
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
    '--accent': item.accent,
    '--sky': item.sky,
    '--canvas': item.canvas,
    '--rail': item.rail,
    '--surface': 'surface' in item ? item.surface : '#ffffff',
    '--on-primary': isDarkPalette(item) ? item.canvas : '#ffffff',
  }
}
