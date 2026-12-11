import { useEffect, useState } from 'react'
import {
  Alert, App, Button, Card, Checkbox, Col, Descriptions, Drawer, Form, Input, Modal, Popconfirm, Progress, Row, Space, Table, Tabs, Tag, Tooltip, Typography,
} from 'antd'
import { CloudUploadOutlined, CodeOutlined, PlusOutlined, ReloadOutlined, SearchOutlined, ThunderboltOutlined } from '@ant-design/icons'
import { api, bytes, post, type EnrollmentToken, type Job, type Server } from '../api'
import { JobStatus, OsIcon, ServerStatus, ago, pct } from './common'
import { SERVICE_KINDS } from '../quotas'
import { ServiceConfig } from './ServerConfig'
import { AgentVersion, OutdatedAgentsAlert, useLatestAgent } from './AgentUpdate'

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
  const [roles, setRoles] = useState<string[]>([])
  const [email, setEmail] = useState('')
  const [linuxRoot, setLinuxRoot] = useState('')
  const [winRoot, setWinRoot] = useState('')
  const latest = useLatestAgent()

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

      <OutdatedAgentsAlert servers={servers} latest={latest} onStarted={() => setTimeout(load, 15000)} />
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
            { title: 'Agent', render: (_, s) => <AgentVersion server={s} latest={latest} onStarted={() => setTimeout(load, 15000)} /> },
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
            <Space direction="vertical" style={{ width: '100%', marginBottom: 8 }}>
              <Space wrap>
                <Typography.Text strong>Vai trò máy chủ:</Typography.Text>
                <Checkbox.Group value={roles} onChange={v => setRoles(v as string[])} options={[
                  { value: 'web', label: 'Web + FTP' }, { value: 'db', label: 'CSDL' }, { value: 'dns', label: 'DNS' },
                ]} />
              </Space>
              {roles.includes('web') && (
                <Input style={{ maxWidth: 360 }} placeholder="Email Let's Encrypt (tuỳ chọn)" value={email} onChange={e => setEmail(e.target.value.trim())} />
              )}
              <Typography.Text type="secondary">
                Có chọn vai trò: lệnh tự cài phần mềm dịch vụ và tạo providers.json. Không chọn: chỉ cài agent, dịch vụ tự khai báo.
              </Typography.Text>
            </Space>
            <Tabs items={[
              { key: 'linux', label: 'Linux', children: (
                <>
                  {roles.includes('web') && (
                    <RootInput value={linuxRoot} onChange={setLinuxRoot} placeholder="/var/www/openhost" valid={safeLinuxRoot(linuxRoot) !== ''}
                      hint="Đường dẫn tuyệt đối, chỉ chữ, số và . _ - / (không dấu cách), ví dụ /data/hosting" />
                  )}
                  <InstallCmd cmd={install.token.linuxInstallCommand + linuxRoleArgs(roles, email, linuxRoot)} note="Chạy bằng quyền root. Cài dịch vụ theo vai trò: Ubuntu, Debian" />
                </>
              ) },
              { key: 'windows', label: 'Windows', children: (
                <>
                  {roles.includes('web') && (
                    <RootInput value={winRoot} onChange={setWinRoot} placeholder="C:\inetpub\openhost" valid={safeWinRoot(winRoot) !== ''}
                      hint="Đường dẫn đầy đủ, ví dụ D:\Hosting. Thư mục FTP sẽ là D:\Hosting-ftp" />
                  )}
                  <InstallCmd cmd={install.token.windowsInstallCommand + windowsRoleArgs(roles, email, winRoot)} note="Chạy trong PowerShell với quyền Administrator. Vai trò CSDL cần SQL Server cài sẵn; DNS cần thêm -PdnsUrl và -PdnsKey" />
                </>
              ) },
            ]} />
          </>
        )}
      </Modal>

      <ServerDrawer server={detail && (servers.find(x => x.id === detail.id) ?? detail)} latest={latest}
        onClose={() => setDetail(undefined)} onChanged={() => setTimeout(load, 15000)} />
    </>
  )
}

const INFO_LABEL: Record<string, string> = {
  hostname: 'Hostname', os: 'Nền tảng', osDescription: 'Hệ điều hành', architecture: 'Kiến trúc', processorCount: 'Số CPU',
  dotnet: 'Runtime', agentVersion: 'Phiên bản agent', uptimeSeconds: 'Thời gian chạy',
}

// An e-mail is passed to a shell: keep only characters an address needs.
const safeEmail = (e: string) => /^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+$/.test(e) ? e : ''

// Folder paths are pasted into a shell command: only accept plain paths, the scripts check them again.
const safeLinuxRoot = (p: string) => /^\/[A-Za-z0-9._/-]+$/.test(p) && !p.includes('..') ? p.replace(/\/+$/, '') : ''
const safeWinRoot = (p: string) => /^[A-Za-z]:\\[^<>:"/|?*'`$]+$/.test(p) && !p.includes('..') ? p.replace(/\\+$/, '') : ''

function linuxRoleArgs(roles: string[], email: string, root: string) {
  if (!roles.length) return ''
  const e = roles.includes('web') ? safeEmail(email) : ''
  const r = roles.includes('web') ? safeLinuxRoot(root) : ''
  return ` --role ${roles.join(',')}` + (e ? ` --email ${e}` : '') + (r ? ` --hosting-root ${r}` : '')
}

function windowsRoleArgs(roles: string[], email: string, root: string) {
  if (!roles.length) return ''
  const e = roles.includes('web') ? safeEmail(email) : ''
  const r = roles.includes('web') ? safeWinRoot(root) : ''
  return ` -Role ${roles.join(',')}` + (e ? ` -Email ${e}` : '') + (r ? ` -HostingRoot '${r}'` : '')
}

function RootInput({ value, onChange, placeholder, valid, hint }: { value: string; onChange: (v: string) => void; placeholder: string; valid: boolean; hint: string }) {
  return (
    <Space direction="vertical" size={2} style={{ width: '100%', marginBottom: 12 }}>
      <Typography.Text strong>Thư mục chứa website (bỏ trống: {placeholder})</Typography.Text>
      <Input style={{ maxWidth: 420 }} placeholder={placeholder} value={value} status={value && !valid ? 'error' : undefined}
        onChange={e => onChange(e.target.value.trim())} />
      <Typography.Text type={value && !valid ? 'danger' : 'secondary'} style={{ fontSize: 12 }}>{hint}</Typography.Text>
    </Space>
  )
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

function ServerDrawer({ server, latest, onClose, onChanged }: { server?: Server; latest: string | null; onClose: () => void; onChanged: () => void }) {
  const [jobs, setJobs] = useState<Job[]>([])
  const [running, setRunning] = useState(false)
  const [result, setResult] = useState<Job>()

  const loadJobs = (s: Server) => api<Job[]>(`/api/servers/${s.id}/jobs`).then(setJobs)
  useEffect(() => { setResult(undefined); if (server) loadJobs(server) }, [server?.id])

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
    <Drawer open={!!s} onClose={onClose} width={820} title={s && <Space><OsIcon os={s.os} />{s.name}</Space>}
      extra={s?.status === 'Online' && <Button type="primary" icon={<ThunderboltOutlined />} loading={running} onClick={check}>Kiểm tra máy chủ</Button>}>
      {s && (
        <Tabs destroyOnHidden items={[
          { key: 'overview', label: 'Tổng quan', children: <>
          <Descriptions column={2} size="small" items={[
            { label: 'Trạng thái', children: <ServerStatus s={s.status} /> },
            { label: 'Lần cuối thấy', children: ago(s.lastSeenAt) },
            { label: 'Hostname', children: s.hostname ?? '–' },
            { label: 'Agent', children: <AgentVersion server={s} latest={latest} onStarted={() => { onChanged(); loadJobs(s) }} /> },
            { label: 'Hệ điều hành', span: 2, children: s.osDescription ?? '–' },
            { label: 'Vai trò', span: 2, children: <Roles s={s} /> },
            { label: 'Địa chỉ IP', span: 2, children: s.ipAddresses.length ? s.ipAddresses.join(', ') : '–' },
            { label: 'Khả năng', span: 2, children: s.capabilities.length ? <Space size={[4, 4]} wrap>{s.capabilities.map(c => <Tag key={c}>{c}</Tag>)}</Space> : '–' },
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
          {s.status === 'Online' && s.capabilities.includes('system.nginx.upgrade') && <NginxCard server={s} onDone={() => loadJobs(s)} />}
          <Typography.Title level={5}>Lịch sử tác vụ</Typography.Title>
          <Table size="small" rowKey="id" dataSource={jobs} pagination={{ pageSize: 8 }} locale={{ emptyText: 'Chưa có tác vụ' }} columns={[
            { title: 'Tác vụ', dataIndex: 'type', render: t => <Typography.Text code>{t}</Typography.Text> },
            { title: 'Trạng thái', dataIndex: 'status', render: st => <JobStatus s={st} /> },
            { title: 'Lần thử', dataIndex: 'attempts' },
            { title: 'Thời gian', dataIndex: 'createdAt', render: ago },
          ]} />
          </> },
          ...(s.capabilities.includes('system.config.get') ? [{ key: 'config', label: 'Cấu hình dịch vụ', children: <ServiceConfig server={s} onJob={() => loadJobs(s)} /> }] : []),
        ]} />
      )}
    </Drawer>
  )
}

type NginxInfo = { packageManager: string; running?: string; installed?: string; candidate?: string; updateAvailable: boolean; packages: string[] }
type NginxUpgrade = { before?: string; after?: string; packageBefore?: string; packageAfter?: string; packages: string[]; changed: boolean }

async function runJob<T>(serverId: string, type: string, maxSeconds: number): Promise<T> {
  let j = await post<Job>(`/api/servers/${serverId}/jobs`, { type })
  const until = Date.now() + maxSeconds * 1000
  while ((j.status === 'Pending' || j.status === 'Running') && Date.now() < until) {
    await new Promise(r => setTimeout(r, 1500))
    j = await api<Job>(`/api/jobs/${j.id}`)
  }
  if (j.status === 'Succeeded' && j.resultJson) return JSON.parse(j.resultJson) as T
  throw new Error(j.error || (j.status === 'Pending' || j.status === 'Running' ? 'Tác vụ vẫn đang chạy, xem lại trong lịch sử tác vụ.' : 'Tác vụ thất bại'))
}

/** Admin: check the nginx version on a Linux web server and upgrade it from the OS repositories. */
function NginxCard({ server, onDone }: { server: Server; onDone: () => void }) {
  const { message } = App.useApp()
  const [info, setInfo] = useState<NginxInfo>()
  const [upgraded, setUpgraded] = useState<NginxUpgrade>()
  const [busy, setBusy] = useState<'check' | 'upgrade'>()
  const [error, setError] = useState<string>()
  useEffect(() => { setInfo(undefined); setUpgraded(undefined); setError(undefined) }, [server.id])

  async function go(kind: 'check' | 'upgrade') {
    setBusy(kind); setError(undefined)
    try {
      if (kind === 'check') setInfo(await runJob<NginxInfo>(server.id, 'system.nginx.check', 180))
      else {
        const r = await runJob<NginxUpgrade>(server.id, 'system.nginx.upgrade', 900)
        setUpgraded(r)
        message.success(r.changed ? `Đã nâng cấp nginx ${r.packageBefore} → ${r.packageAfter}` : `nginx đã là bản mới nhất (${r.packageAfter})`)
        setInfo(await runJob<NginxInfo>(server.id, 'system.nginx.check', 180))
      }
    } catch (e) { setError(e instanceof Error ? e.message : String(e)) } finally { setBusy(undefined); onDone() }
  }

  return (
    <Card size="small" style={{ marginBottom: 16 }} title="Nginx"
      extra={<Space>
        <Button size="small" icon={<SearchOutlined />} loading={busy === 'check'} disabled={!!busy} onClick={() => go('check')}>Kiểm tra phiên bản</Button>
        <Popconfirm title="Nâng cấp nginx?" okText="Nâng cấp" disabled={!info?.updateAvailable}
          description={<div style={{ maxWidth: 320 }}>Cập nhật nginx và các module từ kho phần mềm của máy chủ, giữ nguyên cấu hình, kiểm tra cấu hình (nginx -t) rồi khởi động lại nginx. Website có thể gián đoạn vài giây.</div>}
          onConfirm={() => go('upgrade')}>
          <Button size="small" type="primary" icon={<CloudUploadOutlined />} loading={busy === 'upgrade'} disabled={!!busy || !info?.updateAvailable}>Nâng cấp</Button>
        </Popconfirm>
      </Space>}>
      {!info && !error && <Typography.Text type="secondary">Bấm “Kiểm tra phiên bản” để xem bản đang chạy và bản mới có trong kho.</Typography.Text>}
      {info && <Descriptions column={2} size="small" items={[
        { label: 'Đang chạy', children: info.running ? <Tag>nginx/{info.running}</Tag> : '–' },
        { label: 'Trình quản lý gói', children: info.packageManager },
        { label: 'Gói đã cài', children: info.installed ?? '–' },
        { label: 'Bản mới nhất', children: info.candidate ? <Space>{info.candidate}{info.updateAvailable ? <Tag color="orange">Có bản mới</Tag> : <Tag color="green">Mới nhất</Tag>}</Space> : '–' },
        { label: 'Gói nâng cấp cùng', span: 2, children: <Space size={[4, 4]} wrap>{info.packages.map(p => <Tag key={p} bordered={false}>{p}</Tag>)}</Space> },
      ]} />}
      {upgraded && <Alert style={{ marginTop: 8 }} type="success" showIcon
        message={upgraded.changed ? `Đã nâng cấp nginx ${upgraded.packageBefore} → ${upgraded.packageAfter}` : `nginx đã là bản mới nhất (${upgraded.packageAfter})`}
        description={`nginx -t đạt, đã khởi động lại. Đang chạy nginx/${upgraded.after}. Gói: ${upgraded.packages.join(', ')}`} />}
      {error && <Alert style={{ marginTop: 8 }} type="error" showIcon message="Không thực hiện được" description={error} />}
    </Card>
  )
}
