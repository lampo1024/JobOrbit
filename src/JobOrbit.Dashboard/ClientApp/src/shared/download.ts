/** 本地生成下载文件，避免将管理参数或导出内容写入链接与浏览器存储。
 * @param name 无用户输入的文件名。
 * @param data 服务端已经裁剪过的导出数据。
 */
export function downloadJson(name: string, data: unknown) {
  const url = URL.createObjectURL(
    new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' }),
  )
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
