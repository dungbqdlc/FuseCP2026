import { useEffect, useState } from 'react'
import {
  App, Button, Card, Col, Descriptions, Drawer, Form, Input, Modal, Progress, Row, Space, Table, Tabs, Tag, Tooltip, Typography,
} from 'antd'
import { CodeOutlined, PlusOutlined, ReloadOutlined, ThunderboltOutlined } from '@ant-design/icons'
import { api, bytes, post, type EnrollmentToken, type Job, type Server } from '../api'
import { JobStatus, OsIcon, ServerStatus, ago, pct } from './common'
import { SERVICE_KINDS } from '../quotas'

const Roles = ({ s }: { s: Server }) => s.roles.length
  ? <Space size={4} wrap>{SERVICE_KINDS.filter(k => s.roles.includes(k.kind)).map(k => <Tag key={k.kind} color={k.color} bordered={false}>{k.label}</Tag>)}</Space>
  : <Typography.Text type="secondary">–</Typography.Text>

export function ServersPage() {
  const { message } = App.useApp()
  const [servers, setServers] = useState<Server[]>([])
  const [loading, setLoading] = useState(true)
  const [adding, setAdding] = useState(false)
  const [install, setInstall] = useState<{ server: Server; token: EnrollmentToken }>()
  const [detail, setDetail] = useState<Server>()
  const [form] = Form.useForm()

  const load = () => api<Server[]>('/api/servers').then(setServers).finally(() => setLoading(false))
  useEffect(() => { load(); const t = setInterval(load, 10000); return () => clearInterval(t) }, [])

  async function add(v: { name: string }) {
    try {
      const s = await post<Server>('/api/servers', v)
      setAdding(false)
      form.resetFields()
      load()
      await showInstall(s)
    } catch (e) { message.error((e as Error).message) }
  }

  async function showInstall(s: Server) {
    setInstall({ server: s, token: await post<EnrollmentToken>(`/api/servers/${s.id}/enrollment-token`) })
  }

  return (
    <>
      <div className="page-head">
        <Typography.Title level={2}>Máy chủ</Typography.Title>
        <Space>
          <Button icon={<ReloadOutlined />} onClick={load}>Làm mới</Button>
          <Button type="primary" icon={<PlusOutlined />} onClick={() => setAdding(true)}>Thêm máy chủ</Button>
        </Space>
      </div>

      <Card styles={{ body: { padding: 0 } }}>
        <Table rowKey="id" loading={loading} dataSource={servers} pagination={false}
          onRow={s => ({ onClick: () => setDetail(s), style: { cursor: 'pointer' } })}
          locale={{ emptyText: 'Chưa có máy chủ. Bấm "Thêm máy chủ" để bắt đầu.' }}
          columns={[
            {
              title: 'Máy chủ', render: (_, s) => (
                <Space><OsIcon os={s.os} /><div><b>{s.name}</b><br /><Typography.Text type="secondary">{s.hostname ?? 'chưa kết nối'}</Typography.Text></div></Space>
              ),
            },
            { title: 'Trạng thái', dataIndex: 'status', render: s => <ServerStatus s={s} /> },
            { title: 'Hệ điều hành', dataIndex: 'osDescription', render: v => v ?? '–' },
            { title: 'Vai trò', render: (_, s) => <Roles s={s} /> },
            { title: 'CPU', width: 120, render: (_, s) => s.status === 'Online' ? <Progress percent={Math.round(s.cpuPercent ?? 0)} size="small" /> : '–' },
            {
              title: 'RAM', width: 160, render: (_, s) => s.memoryTotalBytes
                ? <Tooltip title={`${bytes(s.memoryUsedBytes)} / ${bytes(s.memoryTotalBytes)}`}><Progress percent={pct(s.memoryUsedBytes, s.memoryTotalBytes)} size="small" /></Tooltip> : '–',
            },
            {
              title: 'Ổ đĩa', width: 160, render: (_, s) => s.diskTotalBytes
                ? <Tooltip title={`Còn trống ${bytes(s.diskFreeBytes)} / ${bytes(s.diskTotalBytes)}`}><Progress percent={pct(s.diskTotalBytes - (s.diskFreeBytes ?? 0), s.diskTotalBytes)} size="small" /></Tooltip> : '–',
            },
            { title: 'Agent', dataIndex: 'agentVersion', render: v => v ? <Tag>v{v}</Tag> : '–' },
            {
              title: '', width: 150, render: (_, s) => (
                <Button size="small" icon={<CodeOutlined />} onClick={e => { e.stopPropagation(); showInstall(s) }}>
                  {s.enrolled ? 'Cài lại' : 'Lệnh cài đặt'}
                </Button>
              ),
            },
          ]} />
      </Card>

      <Modal title="Thêm máy chủ" open={adding} onCancel={() => setAdding(false)} onOk={() => form.submit()} okText="Thêm và lấy lệnh cài">
        <Form form={form} layout="vertical" onFinish={add}>
          <Form.Item name="name" label="Tên máy chủ" rules={[{ required: true, message: 'Nhập tên' }]} extra="Ví dụ: web-hn-01, win-sql-02">
            <Input autoFocus />
          </Form.Item>
        </Form>
      </Modal>

      <Modal title={`Cài agent cho ${install?.server.name}`} open={!!install} onCancel={() => setInstall(undefined)} footer={null} width={760}>
        {install && (
          <>
            <Typography.Paragraph type="secondary">
              Lệnh dùng một lần, hết hạn lúc {new Date(install.token.expiresAt).toLocaleString('vi-VN')}. Agent tự kết nối ra Panel, không cần mở cổng trên máy chủ.
            </Typography.Paragraph>
            <Tabs items={[
              { key: 'linux', label: 'Linux', children: <InstallCmd cmd={install.token.linuxInstallCommand} note="Chạy bằng quyền root (Ubuntu, Debian, AlmaLinux...)" /> },
              { key: 'windows', label: 'Windows', children: <InstallCmd cmd={install.token.windowsInstallCommand} note="Chạy trong PowerShell với quyền Administrator" /> },
            ]} />
          </>
        )}
      </Modal>

      <ServerDrawer server={detail} onClose={() => setDetail(undefined)} />
    </>
  )
}

const INFO_LABEL: Record<string, string> = {
  hostname: 'Hostname', os: 'Nền tảng', osDescription: 'Hệ điều hành', architecture: 'Kiến trúc', processorCount: 'Số CPU',
  dotnet: 'Runtime', agentVersion: 'Phiên bản agent', uptimeSeconds: 'Thời gian chạy',
}

function InstallCmd({ cmd, note }: { cmd: string; note: string }) {
  return (
    <Space direction="vertical" style={{ width: '100%' }}>
      <Typography.Text type="secondary">{note}</Typography.Text>
      <pre className="code">{cmd}</pre>
      <Typography.Text copyable={{ text: cmd, tooltips: ['Sao chép', 'Đã chép'] }}>Sao chép lệnh</Typography.Text>
    </Space>
  )
}

function ServerDrawer({ server, onClose }: { server?: Server; onClose: () => void }) {
  const [jobs, setJobs] = useState<Job[]>([])
  const [running, setRunning] = useState(false)
  const [result, setResult] = useState<Job>()

  const loadJobs = (s: Server) => api<Job[]>(`/api/servers/${s.id}/jobs`).then(setJobs)
  useEffect(() => { setResult(undefined); if (server) loadJobs(server) }, [server])

  async function check() {
    if (!server) return
    setRunning(true)
    try {
      let j = await post<Job>(`/api/servers/${server.id}/jobs`, { type: 'system.info' })
      for (let i = 0; i < 20 && (j.status === 'Pending' || j.status === 'Running'); i++) {
        await new Promise(r => setTimeout(r, 500))
        j = await api<Job>(`/api/jobs/${j.id}`)
      }
      setResult(j)
      loadJobs(server)
    } finally { setRunning(false) }
  }

  const gauge = (label: string, percent: number, sub: string) => (
    <Card size="small" style={{ textAlign: 'center' }}>
      <Progress type="dashboard" percent={percent} size={96} strokeColor={percent > 85 ? '#dc2626' : percent > 65 ? '#f59e0b' : '#2563eb'} />
      <div><b>{label}</b></div>
      <Typography.Text type="secondary" style={{ fontSize: 12 }}>{sub}</Typography.Text>
    </Card>
  )

  const s = server
  return (
    <Drawer open={!!s} onClose={onClose} width={640} title={s && <Space><OsIcon os={s.os} />{s.name}</Space>}
      extra={s?.status === 'Online' && <Button type="primary" icon={<ThunderboltOutlined />} loading={running} onClick={check}>Kiểm tra máy chủ</Button>}>
      {s && (
        <>
          <Descriptions column={2} size="small" items={[
            { label: 'Trạng thái', children: <ServerStatus s={s.status} /> },
            { label: 'Lần cuối thấy', children: ago(s.lastSeenAt) },
            { label: 'Hostname', children: s.hostname ?? '–' },
            { label: 'Agent', children: s.agentVersion ? `v${s.agentVersion}` : '–' },
            { label: 'Hệ điều hành', span: 2, children: s.osDescription ?? '–' },
            { label: 'Vai trò', span: 2, children: <Roles s={s} /> },
            { label: 'Địa chỉ IP', span: 2, children: s.ipAddresses.length ? s.ipAddresses.join(', ') : '–' },
            { label: 'Khả năng', span: 2, children: s.capabilities.length ? s.capabilities.map(c => <Tag key={c}>{c}</Tag>) : '–' },
          ]} />
          {s.status === 'Online' && (
            <Row gutter={12} style={{ margin: '16px 0' }}>
              <Col span={8}>{gauge('CPU', Math.round(s.cpuPercent ?? 0), `${s.cpuPercent ?? 0}%`)}</Col>
              <Col span={8}>{gauge('RAM', pct(s.memoryUsedBytes, s.memoryTotalBytes), `${bytes(s.memoryUsedBytes)} / ${bytes(s.memoryTotalBytes)}`)}</Col>
              <Col span={8}>{gauge('Ổ đĩa', pct((s.diskTotalBytes ?? 0) - (s.diskFreeBytes ?? 0), s.diskTotalBytes), `trống ${bytes(s.diskFreeBytes)}`)}</Col>
            </Row>
          )}
          {result && (
            <Card size="small" title={<Space>Kết quả kiểm tra <JobStatus s={result.status} /></Space>} style={{ marginBottom: 16 }}>
              {result.resultJson
                ? <Descriptions column={2} size="small" items={Object.entries(JSON.parse(result.resultJson)).map(([k, v]) => ({ label: INFO_LABEL[k] ?? k, children: k === 'uptimeSeconds' ? `${Math.floor(Number(v) / 3600)} giờ ${Math.floor((Number(v) % 3600) / 60)} phút` : String(v) }))} />
                : <Typography.Text type="danger">{result.error}</Typography.Text>}
            </Card>
          )}
          <Typography.Title level={5}>Lịch sử tác vụ</Typography.Title>
          <Table size="small" rowKey="id" dataSource={jobs} pagination={{ pageSize: 8 }} locale={{ emptyText: 'Chưa có tác vụ' }} columns={[
            { title: 'Tác vụ', dataIndex: 'type', render: t => <Typography.Text code>{t}</Typography.Text> },
            { title: 'Trạng thái', dataIndex: 'status', render: st => <JobStatus s={st} /> },
            { title: 'Lần thử', dataIndex: 'attempts' },
            { title: 'Thời gian', dataIndex: 'createdAt', render: ago },
          ]} />
        </>
      )}
    </Drawer>
  )
}
