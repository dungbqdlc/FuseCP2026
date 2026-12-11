import { useEffect, useState } from 'react'
import { Alert, App, Button, Popconfirm, Space, Tag, Tooltip } from 'antd'
import { CloudSyncOutlined } from '@ant-design/icons'
import { api, post, type Job, type Server } from '../api'

/** Agent version the panel serves (null: no agent binaries in its downloads folder). */
export function useLatestAgent() {
  const [latest, setLatest] = useState<string | null>(null)
  useEffect(() => { api<{ panel: string; agent?: string | null }>('/api/system/version').then(v => setLatest(v.agent ?? null)).catch(() => {}) }, [])
  return latest
}

export const canSelfUpdate = (s: Server) => s.capabilities.includes('agent.update')
const updatable = (s: Server) => s.agentOutdated && s.status === 'Online' && canSelfUpdate(s)

/** Starts the update job and waits for the agent's answer (it restarts right after). */
async function runUpdate(s: Server): Promise<Job> {
  let j = await post<Job>(`/api/servers/${s.id}/agent-update`)
  for (let i = 0; i < 120 && (j.status === 'Pending' || j.status === 'Running'); i++) {
    await new Promise(r => setTimeout(r, 1000))
    j = await api<Job>(`/api/jobs/${j.id}`)
  }
  return j
}

function resultMessage(j: Job) {
  try { return (JSON.parse(j.resultJson ?? '{}') as { message?: string }).message } catch { return undefined }
}

export function AgentVersion({ server: s, latest, onStarted }: { server: Server; latest: string | null; onStarted?: () => void }) {
  const { message } = App.useApp()
  const [busy, setBusy] = useState(false)
  if (!s.agentVersion) return <>–</>

  async function update() {
    setBusy(true)
    try {
      const j = await runUpdate(s)
      if (j.status === 'Succeeded') { message.success(resultMessage(j) ?? 'Đã gửi lệnh cập nhật.', 8); onStarted?.() }
      else message.error(j.error ?? 'Agent chưa trả lời.', 10)
    } catch (e) { message.error((e as Error).message) } finally { setBusy(false) }
  }

  return (
    <Space size={4} wrap onClick={e => e.stopPropagation()}>
      <Tag>v{s.agentVersion}</Tag>
      {s.agentOutdated && latest && (
        canSelfUpdate(s) ? (
          <Popconfirm title={`Cập nhật agent lên v${latest}?`} description="Agent khởi động lại; nếu không kết nối lại được sẽ tự quay về bản cũ."
            okText="Cập nhật" onConfirm={update} disabled={s.status !== 'Online'}>
            <Tooltip title={s.status !== 'Online' ? 'Máy chủ đang offline' : undefined}>
              <Button size="small" type="primary" ghost icon={<CloudSyncOutlined />} loading={busy} disabled={s.status !== 'Online'}>Cập nhật v{latest}</Button>
            </Tooltip>
          </Popconfirm>
        ) : (
          <Tooltip title="Agent này chưa có chức năng tự cập nhật: chạy lại lệnh cài (nút Lệnh cài) một lần trên máy chủ.">
            <Tag color="orange">Có v{latest}</Tag>
          </Tooltip>
        )
      )}
    </Space>
  )
}

/** Banner above the server list when some agents are older than the panel. */
export function OutdatedAgentsAlert({ servers, latest, onStarted }: { servers: Server[]; latest: string | null; onStarted: () => void }) {
  const { message } = App.useApp()
  const [busy, setBusy] = useState(false)
  const outdated = servers.filter(s => s.agentOutdated)
  if (!latest || outdated.length === 0) return null
  const ready = outdated.filter(updatable)
  const manual = outdated.filter(s => !canSelfUpdate(s))

  async function updateAll() {
    setBusy(true)
    try {
      const results = await Promise.allSettled(ready.map(runUpdate))
      const ok = results.filter(r => r.status === 'fulfilled' && r.value.status === 'Succeeded').length
      if (ok === ready.length) message.success(`Đã gửi lệnh cập nhật cho ${ok} máy chủ. Phiên bản mới hiện sau khi agent kết nối lại.`, 8)
      else message.warning(`${ok}/${ready.length} máy chủ nhận lệnh cập nhật; xem tab Tổng quan của từng máy để biết lỗi.`, 10)
      onStarted()
    } finally { setBusy(false) }
  }

  return (
    <Alert type="warning" showIcon style={{ marginBottom: 16 }}
      message={`${outdated.length} máy chủ đang chạy agent cũ hơn panel (v${latest}).`}
      description={manual.length > 0
        ? `Chưa tự cập nhật được (agent quá cũ, cần chạy lại lệnh cài một lần): ${manual.map(s => s.name).join(', ')}.`
        : undefined}
      action={ready.length > 0 && (
        <Popconfirm title={`Cập nhật agent trên ${ready.length} máy chủ?`} okText="Cập nhật" onConfirm={updateAll}>
          <Button size="small" type="primary" icon={<CloudSyncOutlined />} loading={busy}>Cập nhật tất cả</Button>
        </Popconfirm>
      )} />
  )
}
