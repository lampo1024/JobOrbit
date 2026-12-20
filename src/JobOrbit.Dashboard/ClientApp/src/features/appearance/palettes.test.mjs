import test from 'node:test'
import assert from 'node:assert/strict'
import { isDarkPalette, palettes, paletteStyle, resolvePalette } from './palettes.ts'

test('七套配色均可恢复，每套提供完整的界面和图表颜色', () => {
  assert.equal(new Set(palettes.map((p) => p.primary)).size, 7)
  for (const palette of palettes) {
    assert.equal(resolvePalette(palette.id), palette)
    for (const color of Object.values(paletteStyle(palette))) assert.match(color, /^#[a-f0-9]{6}$/i)
  }
})

test('七套主题中的链接和主按钮文字达到 4.5:1 对比度', () => {
  // 将 sRGB 线性化后计算相对亮度，避免只按色值的大小判断可读性。
  function luminance(hex) {
    const [r, g, b] = hex
      .slice(1)
      .match(/../g)
      .map((pair) => {
        const c = Number.parseInt(pair, 16) / 255
        return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4
      })
    return 0.2126 * r + 0.7152 * g + 0.0722 * b
  }
  const dark = palettes.filter(isDarkPalette)
  assert.deepEqual(
    dark.map((p) => p.id),
    ['midnight', 'pine'],
  )
  for (const palette of palettes) {
    const tokens = paletteStyle(palette)
    for (const background of [
      palette.canvas,
      palette.rail,
      tokens['--surface'],
      tokens['--on-primary'],
    ]) {
      const a = luminance(palette.primary)
      const b = luminance(background)
      const ratio = (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05)
      assert.ok(ratio >= 4.5, palette.name + ' 在 ' + background + ' 上的对比度为 ' + ratio)
    }
  }
})

test('首次访问或偏好无效时使用星轨蓝', () => {
  for (const bad of [null, '', 'custom', '__proto__']) assert.equal(resolvePalette(bad).id, 'orbit')
})
