import { useEffect, useState } from 'react'
import { Alert, App, Button, Card, Col, Empty, Form, Input, Popconfirm, Row, Select, Space, Spin, Tag, Typography } from 'antd'
import { ReloadOutlined, SaveOutlined } from '@ant-design/icons'
import { api, post, type Job, type Server } from '../api'

type Setting = {
  key: string; label: string; kind: 'int' | 'size' | 'bool' | 'enum' | 'text' | 'autoInt' | 'portRange'
  value?: string | null; default?: string | null; hint?: string | null; min: number; max: number; options?: string[] | null; restart: boolean
}
type Group = { id: string; title: string; service: string; settings: Setting[]; applyNote?: string | null; error?: string | null }
type Snapshot = { os: string; providersPath: string; providers: string; groups: Group[] }
type SetResult = { applied: string[]; providersSaved: boolean; agentRestart?: string | null }

const SERVICE_COLOR: Record<string, string> = { nginx: 'green', iis: 'blue', php: 'purple', ftp: 'orange', mysql: 'cyan', mssql: 'geekblue' }
// Saving these restarts the service (open connections drop), so ask first.
const RESTARTS = new Set(['ftp', 'mysql'])

async function runJob<T>(serverId: string, type: string, payload: unknown, maxSeconds: number): Promise<T> {
  let j = await post<Job>(`/api/servers/${serverId}/jobs`, { type, payload })
  const until = Date.now() + maxSeconds * 1000
  while ((j.status === 'Pending' || j.status === 'Running') && Date.now() < until) {
    await new Promise(r => setTimeout(r, 1000))
    j = await api<Job>(`/api/jobs/${j.id}`)
  }
  if (j.status === 'Succeeded' && j.resultJson) return JSON.parse(j.resultJson) as T
  throw new Error(j.error || (j.status === 'Pending' || j.status === 'Running' ? 'Tác vụ vẫn đang chạy, xem lại trong lịch sử tác vụ.' : 'Tác vụ thất bại'))
}

/** Admin: server-wide settings of nginx/IIS, PHP, FTP and databases, plus the agent's providers.json. */
export function ServiceConfig({ server, onJob }: { server: Server; onJob: () => void }) {
  const [snap, setSnap] = useState<Snapshot>()
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string>()

  async function load() {
    setLoading(true); setError(undefined)
    try { setSnap(await runJob<Snapshot>(server.id, 'system.config.get', {}, 90)) }
    catch (e) { setError(e instanceof Error ? e.message : String(e)) }
    finally { setLoading(false); onJob() }
  }
  useEffect(() => { setSnap(undefined); load() }, [server.id]) // eslint-disable-line react-hooks/exhaustive-deps

  if (server.status !== 'Online') return <Alert type="warning" showIcon message="Máy chủ đang offline: không đọc được cấu hình." />
  return (
    <Space direction="vertical" style={{ width: '100%' }} size="middle">
      <Space style={{ width: '100%', justifyContent: 'space-between' }}>
        <Typography.Text type="secondary">Thông số chung của dịch vụ trên máy này (không phải từng website). Để trống một ô = dùng giá trị mặc định.</Typography.Text>
        <Button icon={<ReloadOutlined />} loading={loading} onClick={load}>Tải lại</Button>
      </Space>
      {error && <Alert type="error" showIcon message="Không đọc được cấu hình" description={error} />}
      {!snap && loading && <div style={{ textAlign: 'center', padding: 32 }}><Spin /></div>}
      {snap && snap.groups.length === 0 && <Empty description="Máy này chưa bật dịch vụ nào. Bật dịch vụ trong providers.json bên dưới." />}
      {snap?.groups.map(g => <GroupCard key={g.id} server={server} group={g} onSaved={load} />)}
      {snap && <ProvidersCard server={server} snap={snap} onSaved={() => setTimeout(load, 10000)} />}
    </Space>
  )
}

function placeholder(s: Setting) {
  return s.default ? `Mặc định: ${s.default}` : 'Mặc định'
}

// Form.Item passes value/onChange to its child: forward them to the real input.
function SettingInput({ s, ...field }: { s: Setting; value?: string; onChange?: (v: unknown) => void }) {
  if (s.kind === 'bool')
    return <Select {...field} options={[{ value: '', label: placeholder(s) }, { value: 'on', label: 'Bật' }, { value: 'off', label: 'Tắt' }]} />
  if (s.kind === 'enum')
    return <Select {...field} options={[{ value: '', label: placeholder(s) }, ...(s.options ?? []).map(o => ({ value: o, label: o }))]} />
  return <Input {...field} placeholder={placeholder(s)} allowClear />
}

const PATTERN: Record<string, RegExp> = {
  int: /^\d+$/, size: /^\d+[kKmMgG]?$/, autoInt: /^(auto|\d+)$/i, portRange: /^\d{4,5}\s*[- ]\s*\d{4,5}$/, text: /^[A-Za-z0-9_./:+-]{1,64}$/,
}

function GroupCard({ server, group, onSaved }: { server: Server; group: Group; onSaved: () => void }) {
  const { message } = App.useApp()
  const [form] = Form.useForm()
  const [saving, setSaving] = useState(false)
  const [result, setResult] = useState<string[]>()
  const [error, setError] = useState<string>()
  const initial = Object.fromEntries(group.settings.map(s => [s.key, s.value ?? '']))
  useEffect(() => { form.setFieldsValue(initial); setResult(undefined) }, [group]) // eslint-disable-line react-hooks/exhaustive-deps

  async function save() {
    const v = await form.validateFields()
    const changed = Object.fromEntries(Object.entries(v).filter(([k, x]) => (x ?? '') !== initial[k]).map(([k, x]) => [`${group.id}.${k}`, String(x ?? '').trim()]))
    if (Object.keys(changed).length === 0) { message.info('Không có thay đổi'); return }
    setSaving(true); setError(undefined)
    try {
      const r = await runJob<SetResult>(server.id, 'system.config.set', { values: changed }, 300)
      setResult(r.applied); message.success(r.applied.join(' '))
      onSaved()
    } catch (e) { setError(e instanceof Error ? e.message : String(e)) } finally { setSaving(false) }
  }

  const restarts = RESTARTS.has(group.service) || group.settings.some(s => s.restart)
  const saveButton = <Button type="primary" size="small" icon={<SaveOutlined />} loading={saving} disabled={!!group.error}>Lưu và áp dụng</Button>
  return (
    <Card size="small" title={<Space><Tag color={SERVICE_COLOR[group.service]} bordered={false}>{group.service}</Tag>{group.title}</Space>}
      extra={restarts
        ? <Popconfirm title={`Khởi động lại ${group.title}?`} description="Lưu sẽ khởi động lại dịch vụ, các kết nối đang mở bị ngắt." okText="Lưu" onConfirm={save}>{saveButton}</Popconfirm>
        : <span onClick={save}>{saveButton}</span>}>
      {group.error && <Alert type="error" showIcon style={{ marginBottom: 12 }} message="Không đọc được cấu hình dịch vụ" description={group.error} />}
      <Form form={form} layout="vertical" size="small" initialValues={initial} disabled={!!group.error}>
        <Row gutter={12}>
          {group.settings.map(s => (
            <Col span={12} key={s.key}>
              <Form.Item name={s.key} label={<Space size={4}>{s.label}{s.restart && <Tag bordered={false} color="orange" style={{ fontSize: 11 }}>khởi động lại</Tag>}</Space>}
                tooltip={s.key} extra={s.hint ?? undefined}
                rules={PATTERN[s.kind] ? [{ pattern: PATTERN[s.kind], message: 'Giá trị không hợp lệ' }] : undefined}>
                <SettingInput s={s} />
              </Form.Item>
            </Col>
          ))}
        </Row>
      </Form>
      {group.applyNote && <Typography.Text type="secondary" style={{ fontSize: 12 }}>{group.applyNote}</Typography.Text>}
      {result && <Alert style={{ marginTop: 8 }} type="success" showIcon message={result.join(' ')} />}
      {error && <Alert style={{ marginTop: 8 }} type="error" showIcon message="Không áp dụng được" description={error} />}
    </Card>
  )
}

function ProvidersCard({ server, snap, onSaved }: { server: Server; snap: Snapshot; onSaved: () => void }) {
  const { message } = App.useApp()
  const [text, setText] = useState(snap.providers)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState<string>()
  useEffect(() => setText(snap.providers), [snap.providers])

  let parseError: string | undefined
  try { JSON.parse(text) } catch (e) { parseError = (e as Error).message }

  async function save() {
    setSaving(true); setError(undefined)
    try {
      const r = await runJob<SetResult>(server.id, 'system.config.set', { providers: text }, 120)
      message.success(r.applied.join(' '))
      if (r.providersSaved) onSaved()
    } catch (e) { setError(e instanceof Error ? e.message : String(e)) } finally { setSaving(false) }
  }

  return (
    <Card size="small" title={<Space><Tag bordered={false}>agent</Tag>providers.json</Space>}
      extra={<Popconfirm title="Lưu providers.json?" okText="Lưu" disabled={!!parseError || text === snap.providers}
        description={<div style={{ maxWidth: 320 }}>Bản cũ được sao lưu cạnh tệp. Agent tự khởi động lại để bật/tắt dịch vụ theo tệp mới (vài giây offline).</div>}
        onConfirm={save}>
        <Button size="small" type="primary" icon={<SaveOutlined />} loading={saving} disabled={!!parseError || text === snap.providers}>Lưu</Button>
      </Popconfirm>}>
      <Typography.Paragraph type="secondary" style={{ fontSize: 12 }}>
        <Typography.Text code>{snap.providersPath}</Typography.Text>: dịch vụ nào agent được quản lý và thông số kết nối (xem README).
      </Typography.Paragraph>
      <Input.TextArea value={text} onChange={e => setText(e.target.value)} autoSize={{ minRows: 8, maxRows: 24 }} spellCheck={false}
        style={{ fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, monospace', fontSize: 12 }} />
      {parseError && <Typography.Text type="danger" style={{ fontSize: 12 }}>JSON không hợp lệ: {parseError}</Typography.Text>}
      {error && <Alert style={{ marginTop: 8 }} type="error" showIcon message="Không lưu được" description={error} />}
    </Card>
  )
}
