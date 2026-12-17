const webview = window.chrome?.webview
const pending = new Map()
let serial = 0

webview?.addEventListener('message', ({ data }) => {
  const entry = pending.get(data?.id)
  if (!entry) return
  clearTimeout(entry.timer)
  pending.delete(data.id)
  if (data.error) entry.reject(new Error(data.error))
  else entry.resolve(data.result)
})

export function request(action, data = {}) {
  return new Promise((resolve, reject) => {
    if (!webview) return reject(new Error('请通过知屿桌面应用打开管理界面。'))
    const id = ++serial
    // Native dialogs can remain open while users browse their folders.
    const timer = action === 'list' ? setTimeout(() => {
      pending.delete(id)
      reject(new Error('读取知识库超时，请稍后重试。'))
    }, 15000) : null
    pending.set(id, { resolve, reject, timer })
    try {
      webview.postMessage({ id, action, data })
    } catch (error) {
      clearTimeout(timer)
      pending.delete(id)
      reject(error)
    }
  })
}
