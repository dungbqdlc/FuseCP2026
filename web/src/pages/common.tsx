import { Badge, Tag } from 'antd'
import { LinuxOutlined, WindowsOutlined, QuestionCircleOutlined } from '@ant-design/icons'
import type { Job, Server } from '../api'

export const SERVER_STATUS: Record<Server['status'], { text: string; status: 'success' | 'error' | 'default' | 'warning' }> = {
  Online: { text: 'Trực tuyến', status: 'success' },
  Offline: { text: 'Mất kết nối', status: 'error' },
  Pending: { text: 'Chờ cài agent', status: 'warning' },
  Disabled: { text: 'Đã tắt', status: 'default' },
}

export const ServerStatus = ({ s }: { s: Server['status'] }) => <Badge status={SERVER_STATUS[s].status} text={SERVER_STATUS[s].text} />

export const OsIcon = ({ os }: { os?: string }) =>
  os === 'linux' ? <LinuxOutlined className="os-icon" style={{ color: '#f59e0b' }} />
    : os === 'windows' ? <WindowsOutlined className="os-icon" style={{ color: '#0ea5e9' }} />
      : <QuestionCircleOutlined className="os-icon" style={{ color: '#94a3b8' }} />

const JOB: Record<Job['status'], [string, string]> = {
  Pending: ['default', 'Đang chờ'], Running: ['processing', 'Đang chạy'], Succeeded: ['success', 'Thành công'], Failed: ['error', 'Lỗi'],
}
export const JobStatus = ({ s }: { s: Job['status'] }) => <Tag color={JOB[s][0]}>{JOB[s][1]}</Tag>

export const pct = (used?: number, total?: number) => (used != null && total ? Math.round((used / total) * 100) : 0)
export const ago = (iso?: string) => {
  if (!iso) return '–'
  const s = Math.round((Date.now() - new Date(iso).getTime()) / 1000)
  if (s < 60) return `${Math.max(s, 0)} giây trước`
  if (s < 3600) return `${Math.round(s / 60)} phút trước`
  if (s < 86400) return `${Math.round(s / 3600)} giờ trước`
  return new Date(iso).toLocaleDateString('vi-VN')
}
