<script setup lang="ts">
import { onMounted, ref } from 'vue'
const sky = ref<HTMLCanvasElement>()
const { light } = defineProps<{ light: boolean }>()
// 一次性绘制固定星图与地平线。按视口拉伸背景，不在每次 SSE 更新或动画帧中重绘。
onMounted(() => {
  const c = sky.value?.getContext('2d')
  if (!c) return
  let seed = 817
  function rng() {
    seed = (Math.imul(1664525, seed) + 1013904223) >>> 0
    return seed / 4294967296
  }
  const w = 2200,
    h = 1400
  const mist = (x: number, y: number, r: number, color: string) => {
    const g = c.createRadialGradient(x, y, 0, x, y, r)
    g.addColorStop(0, color)
    // Canvas 对色标逐通道插值。浅底需要沿用光晕自身的 RGB，透明黑会生成一圈灰边。
    g.addColorStop(1, light ? color.slice(0, 7) + '00' : 'transparent')
    c.fillStyle = g
    c.fillRect(x - r, y - r, 2 * r, 2 * r)
  }
  c.fillStyle = light ? '#f3f7ff' : '#040919'
  c.fillRect(0, 0, w, h)
  c.globalCompositeOperation = light ? 'source-over' : 'lighter'
  mist(660, 660, 900, light ? '#80c7ffa6' : '#0b235f')
  mist(1240, 960, 900, light ? '#beb0ff9c' : '#151454')
  mist(100, 1000, 700, light ? '#66dff18f' : '#063567')
  mist(2000, 0, 750, light ? '#acb3f8aa' : '#131138')
  // 分层尘埃带配合不等宽噪声，使远景保留空间纵深。
  for (let i = 0; i < 820; i++) {
    const x = rng() * w
    const y = 1090 - x * 0.42 + Math.sin(x / 188) * 63 + (rng() + rng() + rng() - 1.5) * 340
    mist(x, y, 15 + rng() * 103, light ? '#ffffff20' : i % 2 === 0 ? '#1947c008' : '#763dc00a')
  }
  for (let i = 0; i < 2900; i++) {
    const x = rng() * w,
      y = rng() * h,
      r = rng() ** 4 * 1.6 + 0.25
    c.fillStyle =
      (light ? (i % 3 ? 'rgba(255,255,255,' : 'rgba(80,113,198,') : 'rgba(170,211,255,') +
      (0.2 + rng() * 0.6) +
      ')'
    c.beginPath()
    c.arc(x, y, r, 0, Math.PI * 2)
    c.fill()
    if (r > 1.76) {
      mist(x, y, 16, light ? '#ffffffec' : '#4ba7ff90')
      if (light) c.fillStyle = '#ffffffed'
      c.fillRect(x - 5, y - 0.35, 10, 0.7)
      c.fillRect(x - 0.35, y - 5, 0.7, 10)
    }
  }
  // 行星边缘的多层大气散射和细小灯光，以画布几何生成，不依赖远端图片。
  c.globalCompositeOperation = 'source-over'
  const cx = 540,
    cy = 4640,
    r = 3390
  const halo = c.createRadialGradient(cx, cy, r - 110, cx, cy, r + 230)
  for (const [p, v] of [
    [0, light ? '#c2d9ff' : '#071333'],
    [0.28, light ? '#769af0' : '#304eaa'],
    [0.311, '#62baff'],
    [0.321, light ? '#ffffff' : '#c0f5ff'],
    [0.331, '#69c7ff'],
    [0.36, '#318cfc'],
    [0.43, '#1951ea90'],
    [0.65, '#123ddb29'],
    [1, '#123ddb00'],
  ] as const)
    halo.addColorStop(p, v)
  c.fillStyle = halo
  c.fillRect(0, 900, w, 500)
  c.globalCompositeOperation = 'lighter'
  for (let i = 0; i < 4000; i++) {
    const x = rng() * w,
      y = cy - Math.sqrt(r * r - (x - cx) ** 2) + rng() ** 1.6 * 182
    if (Math.sin(x / 72 + y / 25) + 0.55 * Math.sin(x / 19 - y / 15) > rng() + 0.15) {
      c.fillStyle = i % 6 === 0 ? '#fbb66986' : '#69bbff71'
      c.fillRect(x, y, rng() * 5, rng() * 1.8)
    }
  }
  mist(340, 1256, 170, '#64ceff8c')
  c.save()
  c.translate(340, 1256)
  c.scale(1, 0.055)
  mist(0, 0, 420, '#92dfffaa')
  c.restore()
})
</script>
<template><canvas ref="sky" width="2200" height="1400" aria-hidden="true" /></template>
<style scoped>
canvas {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  pointer-events: none;
  mask-image: linear-gradient(to bottom, #000 80%, #000c 91%, #0004 100%);
}
</style>
