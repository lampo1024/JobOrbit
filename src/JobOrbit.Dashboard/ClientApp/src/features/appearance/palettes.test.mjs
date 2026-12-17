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

test('深色主题与深色侧栏独立，正文链接和主按钮文字达到 4.5:1 对比度', () => {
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
  for (const palette of dark) {
    const tokens = paletteStyle(palette)
    for (const background of [
      palette.canvas,
      palette.rail,
      palette.surface,
      tokens['--on-primary'],
    ])
      assert.ok((luminance(palette.primary) + 0.05) / (luminance(background) + 0.05) >= 4.5)
  }
})

test('首次访问或偏好无效时使用星轨蓝', () => {
  for (const bad of [null, '', 'custom', '__proto__']) assert.equal(resolvePalette(bad).id, 'orbit')
})
