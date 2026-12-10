import { useCallback, useEffect, useMemo, useState } from 'react'
import {
  Alert, App, Badge, Button, Card, Col, Descriptions, Empty, Form, Input, InputNumber, Modal, Popconfirm, Progress, Row,
  Select, Space, Switch, Table, Tabs, Tag, Tooltip, Typography,
} from 'antd'
import {
  ArrowLeftOutlined, CloudOutlined, DatabaseOutlined, DeleteOutlined, EditOutlined, FolderOpenOutlined, GlobalOutlined,
  KeyOutlined, LockOutlined, PlusOutlined, ReloadOutlined, SafetyCertificateOutlined, ThunderboltOutlined,
} from '@ant-design/icons'
import { api, del, genPassword, post, put, type DnsRecord, type PackageDetail, type ServiceItem } from '../api'
import { QUOTAS, SERVICE_KINDS, limitText, quotaLabel } from '../quotas'
import { OsIcon } from './common'

type SiteProps = { siteId: string; domains: string[]; phpVersion: string; enabled: boolean; tls: boolean; forceHttps: boolean; waf?: string }
type DbProps = { user: string; host?: string }
type ZoneProps = { records: DnsRecord[] }
type FtpProps = { folder?: string }

const WAF_MODES = [
  { value: 'off', label: 'Tắt' },
  { value: 'detect', label: 'Chỉ ghi log' },
  { value: 'on', label: 'Bật (chặn)' },
]

const ITEM_STATUS = {
  Provisioning: { status: 'processing', text: 'Đang tạo' },
  Active: { status: 'success', text: 'Hoạt động' },
  Failed: { status: 'error', text: 'Lỗi' },
  Deleting: { status: 'warning', text: 'Đang xóa' },
} as const

function ItemState({ item }: { item: ServiceItem }) {
  const s = ITEM_STATUS[item.status]
  const badge = <Badge status={s.status} text={s.text} />
  return item.error ? <Tooltip title={item.error}>{badge}</Tooltip> : badge
}

const errText = (e: unknown) => (e as Error).message

export function PackageView({ packageId, onBack }: { packageId: string; onBack: () => void }) {
  const [detail, setDetail] = useState<PackageDetail>()
  const [items, setItems] = useState<ServiceItem[]>([])
  const [tab, setTab] = useState('web')

  const reload = useCallback(async () => {
    const [d, i] = await Promise.all([
      api<PackageDetail>(`/api/packages/${packageId}`),
      api<ServiceItem[]>(`/api/packages/${packageId}/items`),
    ])
    setDetail(d)
    setItems(i)
  }, [packageId])

  useEffect(() => { reload() }, [reload])
  // Poll while the agent is still working on something.
  const busy = items.some(i => i.status === 'Provisioning' || i.status === 'Deleting')
  useEffect(() => {
    if (!busy) return
    const t = setInterval(reload, 2500)
    return () => clearInterval(t)
  }, [busy, reload])

  if (!detail) return <Card loading />
  const has = (f: string) => detail.features.includes(f)
  const quota = (k: string) => detail.quotas.find(q => q.key === k)
  const of = <P,>(type: string) => items.filter(i => i.itemType === type) as ServiceItem<P>[]
  const ctx = { base: `/api/packages/${packageId}`, detail, reload }

  const tabs = [
    { key: 'web', icon: <GlobalOutlined />, label: 'Website', count: of('web.sites').length, feature: 'web.site.apply',
      children: <WebsitesTab {...ctx} items={of<SiteProps>('web.sites')} /> },
    { key: 'db', icon: <DatabaseOutlined />, label: 'Database', count: of('db.mysql.databases').length + of('db.mssql.databases').length,
      feature: has('db.mysql.create') ? 'db.mysql.create' : 'db.mssql.create',
      children: <DatabasesTab {...ctx} items={[...of<DbProps>('db.mysql.databases'), ...of<DbProps>('db.mssql.databases')]} /> },
    { key: 'dns', icon: <CloudOutlined />, label: 'DNS', count: of('dns.zones').length, feature: 'dns.zone.apply',
      children: <DnsTab {...ctx} items={of<ZoneProps>('dns.zones')} /> },
    { key: 'ftp', icon: <FolderOpenOutlined />, label: 'FTP', count: of('ftp.accounts').length, feature: 'ftp.account.apply',
      children: <FtpTab {...ctx} items={of<FtpProps>('ftp.accounts')} sites={of<SiteProps>('web.sites')} /> },
  ]

  return (
    <>
      <div className="page-head">
        <Space align="center" size="middle">
          <Button icon={<ArrowLeftOutlined />} onClick={onBack} />
          <div>
            <Typography.Title level={2} style={{ margin: 0 }}>{detail.package.name}</Typography.Title>
            <Typography.Text type="secondary">Gói {detail.planName}</Typography.Text>
          </div>
          {detail.package.status !== 'Active' && <Tag color="warning">Tạm khóa</Tag>}
        </Space>
        <Button icon={<ReloadOutlined />} onClick={reload}>Làm mới</Button>
      </div>

      <Row gutter={[16, 16]}>
        <Col xs={24} lg={9}>
          <Card title="Thông tin máy chủ" size="small" style={{ height: '100%' }}>
            <Descriptions column={1} size="small" items={[
              ...ServerRows(detail),
              { label: 'Tài khoản hệ thống', children: <Typography.Text code copyable>{detail.systemUser}</Typography.Text> },
              { label: 'PHP', children: detail.phpVersions.length ? detail.phpVersions.map(v => <Tag key={v}>{v}</Tag>) : '–' },
            ]} />
          </Card>
        </Col>
        <Col xs={24} lg={15}>
          <Card title="Mức sử dụng" size="small" style={{ height: '100%' }}>
            <Row gutter={[24, 12]}>
              {detail.quotas.filter(q => q.limit !== 0).map(q => {
                const unit = QUOTAS.find(x => x.key === q.key)?.unit
                const percent = q.limit > 0 ? Math.min(100, Math.round((q.used / q.limit) * 100)) : 0
                return (
                  <Col xs={24} sm={12} key={q.key}>
                    <Space style={{ width: '100%', justifyContent: 'space-between' }}>
                      <span>{quotaLabel(q.key)}</span>
                      <Typography.Text type="secondary">{q.used.toLocaleString('vi-VN')} / {limitText(q.limit, unit)}</Typography.Text>
                    </Space>
                    <Progress percent={percent} showInfo={false} size="small"
                      status={percent >= 100 ? 'exception' : 'normal'} strokeColor={percent >= 90 ? undefined : '#2563eb'} />
                  </Col>
                )
              })}
            </Row>
          </Card>
        </Col>
      </Row>

      {detail.servers.some(s => !s.online) && <Alert style={{ marginTop: 16 }} type="warning" showIcon
        message={`Máy chủ ${[...new Set(detail.servers.filter(s => !s.online).map(s => s.serverName))].join(', ')} đang mất kết nối. Các thay đổi sẽ được thực hiện khi agent kết nối lại.`} />}

      <Card style={{ marginTop: 16 }}>
        <Tabs activeKey={tab} onChange={setTab} items={tabs.map(t => ({
          key: t.key,
          label: <Space size={6}>{t.icon}{t.label}<Tag bordered={false}>{t.count}</Tag></Space>,
          disabled: !has(t.feature) && t.count === 0,
          children: !has(t.feature)
            ? <Empty description="Máy chủ của gói chưa bật dịch vụ này" />
            : QUOTA_OF[t.key].every(k => (quota(k)?.limit ?? 0) === 0) && t.count === 0
              ? <Empty description="Gói của bạn không bao gồm dịch vụ này" />
              : t.children,
        }))} />
      </Card>
    </>
  )
}

const QUOTA_OF: Record<string, string[]> = { web: ['web.sites'], db: ['db.mysql.databases', 'db.mssql.databases'], dns: ['dns.zones'], ftp: ['ftp.accounts'] }

/** One row per distinct server: services sharing a server are listed together. */
function ServerRows(detail: PackageDetail) {
  const byServer = new Map<string, PackageDetail['servers']>()
  for (const s of detail.servers) byServer.set(s.serverId, [...(byServer.get(s.serverId) ?? []), s])
  if (byServer.size === 0) return [{ label: 'Máy chủ', children: '–' }]
  return [...byServer.values()].map(group => {
    const s = group[0]
    return {
      label: byServer.size === 1 ? 'Máy chủ' : group.map(g => SERVICE_KINDS.find(k => k.kind === g.kind)?.label ?? g.kind).join(', '),
      children: (
        <Space wrap size={6}>
          <OsIcon os={s.os} />{s.serverName}
          {s.ip && <Typography.Text type="secondary" copyable={{ text: s.ip }}>{s.ip}</Typography.Text>}
          <Badge status={s.online ? 'success' : 'error'} text={s.online ? 'Trực tuyến' : 'Mất kết nối'} />
        </Space>
      ),
    }
  })
}

interface TabProps<P> { base: string; detail: PackageDetail; reload: () => Promise<void>; items: ServiceItem<P>[] }

function canAdd(detail: PackageDetail, key: string) {
  const q = detail.quotas.find(x => x.key === key)
  return !!q && (q.limit === -1 || q.used < q.limit)
}

/* ---------------- Websites ---------------- */

function WebsitesTab({ base, detail, reload, items }: TabProps<SiteProps>) {
  const { message } = App.useApp()
  const [creating, setCreating] = useState(false)
  const [editing, setEditing] = useState<ServiceItem<SiteProps>>()
  const [form] = Form.useForm()
  const [editForm] = Form.useForm()
  const sslReady = detail.features.includes('web.ssl.issue')
  const phpOptions = detail.phpVersions.map(v => ({ value: v, label: `PHP ${v}` }))
  const wafReady = detail.features.includes('waf')
  const setWaf = (s: ServiceItem<SiteProps>, waf: string) => run(() => put(`${base}/websites/${s.id}`, {
    aliases: s.properties.domains.filter(d => d !== s.name), phpVersion: s.properties.phpVersion,
    enabled: s.properties.enabled, forceHttps: s.properties.forceHttps, waf,
  }), `WAF: ${WAF_MODES.find(m => m.value === waf)?.label}`)

  async function run(fn: () => Promise<unknown>, ok: string) {
    try { await fn(); message.success(ok); await reload(); return true } catch (e) { message.error(errText(e)); return false }
  }

  return (
    <>
      <Toolbar
        hint="Mỗi website có thư mục riêng, PHP-FPM pool riêng và chạy dưới tài khoản hệ thống của gói."
        action={<Button type="primary" icon={<PlusOutlined />} disabled={!canAdd(detail, 'web.sites')} onClick={() => setCreating(true)}>Thêm website</Button>} />
      <Table rowKey="id" dataSource={items} pagination={false} locale={{ emptyText: <Empty description="Chưa có website" /> }}
        columns={[
          { title: 'Tên miền', render: (_, s) => (
            <Space direction="vertical" size={0}>
              <Space>
                {s.properties.tls ? <LockOutlined style={{ color: '#16a34a' }} /> : <GlobalOutlined style={{ color: '#94a3b8' }} />}
                <a href={`${s.properties.tls ? 'https' : 'http'}://${s.name}`} target="_blank" rel="noreferrer"><b>{s.name}</b></a>
                {!s.properties.enabled && <Tag color="orange">Tạm dừng</Tag>}
              </Space>
              {s.properties.domains.filter(d => d !== s.name).map(d => <Typography.Text key={d} type="secondary" style={{ fontSize: 12 }}>{d}</Typography.Text>)}
            </Space>) },
          { title: 'PHP', render: (_, s) => <Tag color="purple">{s.properties.phpVersion}</Tag>, width: 90 },
          { title: 'SSL', width: 150, render: (_, s) => s.properties.tls
            ? <Tag icon={<SafetyCertificateOutlined />} color="success">{s.properties.forceHttps ? 'HTTPS bắt buộc' : 'Đã cài'}</Tag>
            : <Tag>Chưa có</Tag> },
          ...(wafReady ? [{ title: <Tooltip title="Tường lửa ứng dụng web (ModSecurity + OWASP CRS)">WAF</Tooltip>, width: 150,
            render: (_: unknown, s: ServiceItem<SiteProps>) => (
              <Select size="small" style={{ width: 130 }} value={s.properties.waf ?? 'off'} options={WAF_MODES}
                disabled={s.status !== 'Active'} onChange={v => setWaf(s, v)} />) }] : []),
          { title: 'Trạng thái', render: (_, s) => <ItemState item={s} />, width: 130 },
          { title: '', width: 170, align: 'right', render: (_, s) => (
            <Space>
              {!s.properties.tls && (
                <Tooltip title={sslReady ? 'Cấp chứng chỉ Let\'s Encrypt miễn phí' : 'Máy chủ chưa bật Let\'s Encrypt'}>
                  <Button size="small" icon={<SafetyCertificateOutlined />} disabled={!sslReady || s.status !== 'Active'}
                    onClick={() => run(() => post(`${base}/websites/${s.id}/ssl`, { forceHttps: detail.features.includes('web.https.redirect') }), 'Đang cấp chứng chỉ SSL')}>SSL</Button>
                </Tooltip>)}
              <Button size="small" icon={<EditOutlined />} disabled={s.status === 'Deleting'} onClick={() => {
                setEditing(s)
                editForm.setFieldsValue({
                  aliases: s.properties.domains.filter(d => d !== s.name), phpVersion: s.properties.phpVersion,
                  enabled: s.properties.enabled, forceHttps: s.properties.forceHttps, waf: s.properties.waf ?? 'off',
                })
              }} />
              <Popconfirm title="Xóa website?" description="Cấu hình web sẽ bị gỡ. Tệp tin được giữ lại." okText="Xóa" okButtonProps={{ danger: true }}
                onConfirm={() => run(() => del(`${base}/websites/${s.id}`), 'Đang xóa website')}>
                <Button size="small" danger icon={<DeleteOutlined />} disabled={s.status === 'Deleting'} />
              </Popconfirm>
            </Space>) },
        ]} />

      <Modal title="Thêm website" open={creating} onCancel={() => setCreating(false)} onOk={() => form.submit()} okText="Tạo website" destroyOnHidden>
        <Form form={form} layout="vertical" initialValues={{ phpVersion: detail.phpVersions.at(-1), www: true }}
          onFinish={async v => {
            const domain = String(v.domain).trim().toLowerCase()
            const aliases = [...(v.www ? [`www.${domain}`] : []), ...(v.aliases ?? [])]
            if (await run(() => post(`${base}/websites`, { domain, aliases, phpVersion: v.phpVersion }), 'Đang tạo website')) {
              setCreating(false); form.resetFields()
            }
          }}>
          <Form.Item name="domain" label="Tên miền chính" rules={[{ required: true, message: 'Nhập tên miền' }]}>
            <Input placeholder="vidu.vn" />
          </Form.Item>
          <Form.Item name="www" valuePropName="checked"><Switch size="small" /> <span style={{ marginLeft: 8 }}>Thêm cả www</span></Form.Item>
          <Form.Item name="aliases" label="Tên miền phụ (tùy chọn)">
            <Select mode="tags" tokenSeparators={[',', ' ']} placeholder="shop.vidu.vn, vidu.com.vn" open={false} />
          </Form.Item>
          <Form.Item name="phpVersion" label="Phiên bản PHP"><Select options={phpOptions} /></Form.Item>
        </Form>
      </Modal>

      <Modal title={`Cấu hình ${editing?.name ?? ''}`} open={!!editing} onCancel={() => setEditing(undefined)} onOk={() => editForm.submit()} okText="Lưu">
        <Form form={editForm} layout="vertical" onFinish={async v => {
          if (await run(() => put(`${base}/websites/${editing!.id}`, v), 'Đang cập nhật website')) setEditing(undefined)
        }}>
          <Form.Item name="aliases" label="Tên miền phụ">
            <Select mode="tags" tokenSeparators={[',', ' ']} open={false} />
          </Form.Item>
          <Form.Item name="phpVersion" label="Phiên bản PHP"><Select options={phpOptions} /></Form.Item>
          <Space size="large">
            <Form.Item name="enabled" label="Đang hoạt động" valuePropName="checked"><Switch /></Form.Item>
            <Form.Item name="forceHttps" label="Bắt buộc HTTPS" valuePropName="checked"><Switch disabled={!editing?.properties.tls || !detail.features.includes('web.https.redirect')} /></Form.Item>
          </Space>
          {wafReady
            ? <Form.Item name="waf" label="Tường lửa WAF (ModSecurity + OWASP CRS)"
                extra="Chỉ ghi log: phát hiện và ghi nhật ký tấn công nhưng không chặn. Bật: chặn yêu cầu độc hại (HTTP 403).">
                <Select options={WAF_MODES} />
              </Form.Item>
            : <Form.Item name="waf" hidden><Input /></Form.Item>}
        </Form>
      </Modal>
    </>
  )
}

/* ---------------- Databases ---------------- */

const ENGINES = [
  { key: 'mysql', label: 'MySQL / MariaDB', feature: 'db.mysql.create', quota: 'db.mysql.databases', type: 'db.mysql.databases', color: 'orange' },
  { key: 'mssql', label: 'SQL Server', feature: 'db.mssql.create', quota: 'db.mssql.databases', type: 'db.mssql.databases', color: 'red' },
] as const

function DatabasesTab({ base, detail, reload, items }: TabProps<DbProps>) {
  const { message, modal } = App.useApp()
  const [creating, setCreating] = useState(false)
  const [pwFor, setPwFor] = useState<ServiceItem<DbProps>>()
  const [form] = Form.useForm()
  const [pwForm] = Form.useForm()
  const prefix = `${detail.systemUser}_`
  const engines = ENGINES.filter(e => detail.features.includes(e.feature) && (detail.quotas.find(q => q.key === e.quota)?.limit ?? 0) !== 0)
  const addable = engines.filter(e => canAdd(detail, e.quota))
  const engineOf = (d: ServiceItem) => ENGINES.find(e => e.type === d.itemType)!

  const showCreds = (d: { name: string; user: string; host?: string; engine: string }, password: string) => modal.success({
    title: 'Thông tin kết nối',
    width: 480,
    content: <Descriptions column={1} size="small" items={[
      { label: 'Loại', children: ENGINES.find(e => e.key === d.engine)?.label },
      { label: 'Máy chủ', children: <Typography.Text code copyable>{d.host ?? 'localhost'}</Typography.Text> },
      { label: 'Database', children: <Typography.Text code copyable>{d.name}</Typography.Text> },
      { label: 'Người dùng', children: <Typography.Text code copyable>{d.user}</Typography.Text> },
      { label: 'Mật khẩu', children: <Typography.Text code copyable>{password}</Typography.Text> },
    ]} />,
  })

  return (
    <>
      <Toolbar hint={<>Tên database và người dùng có tiền tố <Typography.Text code>{prefix}</Typography.Text>. Chỉ website của gói kết nối được.</>}
        action={<Button type="primary" icon={<PlusOutlined />} disabled={addable.length === 0}
          onClick={() => { form.setFieldsValue({ password: genPassword(), engine: addable[0]?.key }); setCreating(true) }}>Thêm database</Button>} />
      <Table rowKey="id" dataSource={items} pagination={false} locale={{ emptyText: <Empty description="Chưa có database" /> }}
        columns={[
          { title: 'Database', render: (_, d) => <Space><DatabaseOutlined style={{ color: '#2563eb' }} /><Typography.Text strong copyable>{d.name}</Typography.Text></Space> },
          ...(engines.length > 1 || items.some(d => d.itemType === 'db.mssql.databases')
            ? [{ title: 'Loại', width: 140, render: (_: unknown, d: ServiceItem<DbProps>) => <Tag color={engineOf(d).color} bordered={false}>{engineOf(d).label}</Tag> }] : []),
          { title: 'Người dùng', render: (_, d) => <Typography.Text code>{d.properties.user}</Typography.Text> },
          { title: 'Máy chủ kết nối', render: (_, d) => <Typography.Text copyable={{ text: d.properties.host ?? 'localhost' }} type="secondary">{d.properties.host ?? 'localhost'}</Typography.Text>, width: 170 },
          { title: 'Trạng thái', render: (_, d) => <ItemState item={d} />, width: 130 },
          { title: '', width: 120, align: 'right', render: (_, d) => (
            <Space>
              <Tooltip title="Đổi mật khẩu"><Button size="small" icon={<KeyOutlined />} disabled={d.status !== 'Active'}
                onClick={() => { pwForm.setFieldsValue({ password: genPassword() }); setPwFor(d) }} /></Tooltip>
              <Popconfirm title="Xóa database?" description="Toàn bộ dữ liệu sẽ mất và không khôi phục được." okText="Xóa" okButtonProps={{ danger: true }}
                onConfirm={async () => { try { await del(`${base}/databases/${d.id}`); message.success('Đang xóa database'); reload() } catch (e) { message.error(errText(e)) } }}>
                <Button size="small" danger icon={<DeleteOutlined />} disabled={d.status === 'Deleting'} />
              </Popconfirm>
            </Space>) },
        ]} />

      <Modal title="Thêm database" open={creating} onCancel={() => setCreating(false)} onOk={() => form.submit()} okText="Tạo database">
        <Form form={form} layout="vertical" onFinish={async v => {
          try {
            const item = await post<ServiceItem<DbProps>>(`${base}/databases`, v)
            setCreating(false); form.resetFields(); reload()
            showCreds({ name: item.name, user: item.properties.user, host: item.properties.host, engine: v.engine }, v.password)
          } catch (e) { message.error(errText(e)) }
        }}>
          {addable.length > 1 && (
            <Form.Item name="engine" label="Loại database">
              <Select options={addable.map(e => ({ value: e.key, label: e.label }))} />
            </Form.Item>
          )}
          {addable.length <= 1 && <Form.Item name="engine" hidden><Input /></Form.Item>}
          <Form.Item name="name" label="Tên database" rules={[{ required: true, message: 'Nhập tên' }, { pattern: /^[a-z][a-z0-9_]*$/, message: 'Chỉ chữ thường, số và _' }]}>
            <Input addonBefore={prefix} placeholder="wordpress" maxLength={32 - prefix.length} />
          </Form.Item>
          <PasswordField />
        </Form>
      </Modal>

      <Modal title={`Đổi mật khẩu ${pwFor?.properties.user ?? ''}`} open={!!pwFor} onCancel={() => setPwFor(undefined)} onOk={() => pwForm.submit()} okText="Đổi mật khẩu">
        <Form form={pwForm} layout="vertical" onFinish={async v => {
          try {
            const updated = await post<ServiceItem<DbProps>>(`${base}/databases/${pwFor!.id}/password`, v)
            setPwFor(undefined); reload()
            showCreds({ name: updated.name, user: updated.properties.user, host: updated.properties.host, engine: engineOf(updated).key }, v.password)
          } catch (e) { message.error(errText(e)) }
        }}><PasswordField /></Form>
      </Modal>
    </>
  )
}

/* ---------------- DNS ---------------- */

const RECORD_TYPES = ['A', 'AAAA', 'CNAME', 'MX', 'TXT', 'SRV', 'CAA', 'NS']
const TYPE_COLOR: Record<string, string> = { A: 'blue', AAAA: 'geekblue', CNAME: 'cyan', MX: 'purple', TXT: 'gold', SRV: 'magenta', CAA: 'green', NS: 'volcano' }

function DnsTab({ base, detail, reload, items }: TabProps<ZoneProps>) {
  const { message } = App.useApp()
  const [selected, setSelected] = useState<string>()
  const [creating, setCreating] = useState(false)
  const [form] = Form.useForm()
  const zone = items.find(z => z.id === selected) ?? items[0]

  return (
    <>
      <Toolbar
        hint="Bản ghi SOA và NS của tên miền gốc do máy chủ DNS quản lý."
        action={
          <Space>
            {items.length > 1 && <Select style={{ width: 220 }} value={zone?.id} onChange={setSelected}
              options={items.map(z => ({ value: z.id, label: z.name }))} />}
            <Button type="primary" icon={<PlusOutlined />} disabled={!canAdd(detail, 'dns.zones')} onClick={() => setCreating(true)}>Thêm zone</Button>
          </Space>} />
      {!zone ? <Empty description="Chưa có DNS zone" /> : <ZoneEditor key={zone.id + zone.status} base={base} zone={zone} reload={reload} />}

      <Modal title="Thêm DNS zone" open={creating} onCancel={() => setCreating(false)} onOk={() => form.submit()} okText="Tạo zone">
        <Form form={form} layout="vertical" onFinish={async v => {
          try {
            const z = await post<ServiceItem>(`${base}/dns-zones`, { zone: String(v.zone).trim().toLowerCase() })
            message.success('Đang tạo zone'); setCreating(false); form.resetFields(); setSelected(z.id); reload()
          } catch (e) { message.error(errText(e)) }
        }}>
          <Form.Item name="zone" label="Tên miền" rules={[{ required: true, message: 'Nhập tên miền' }]}
            extra={detail.serverIp ? `Tự tạo bản ghi A @ → ${detail.serverIp} và CNAME www → @` : undefined}>
            <Input placeholder="vidu.vn" />
          </Form.Item>
        </Form>
      </Modal>
    </>
  )
}

type Row = DnsRecord & { key: number }

function ZoneEditor({ base, zone, reload }: { base: string; zone: ServiceItem<ZoneProps>; reload: () => Promise<void> }) {
  const { message } = App.useApp()
  const initial = useMemo(() => (zone.properties.records ?? []).map((r, i) => ({ ...r, key: i })), [zone])
  const [rows, setRows] = useState<Row[]>(initial)
  const [saving, setSaving] = useState(false)
  const dirty = JSON.stringify(rows.map(({ key: _, ...r }) => r)) !== JSON.stringify(initial.map(({ key: _, ...r }) => r))
  const set = (key: number, patch: Partial<DnsRecord>) => setRows(rs => rs.map(r => (r.key === key ? { ...r, ...patch } : r)))

  async function save() {
    setSaving(true)
    try {
      await put(`${base}/dns-zones/${zone.id}`, { records: rows.map(({ key: _, ...r }) => ({ ...r, priority: r.type === 'MX' || r.type === 'SRV' ? r.priority ?? 10 : null })) })
      message.success('Đang cập nhật DNS')
      await reload()
    } catch (e) { message.error(errText(e)) } finally { setSaving(false) }
  }

  return (
    <>
      <Space style={{ width: '100%', justifyContent: 'space-between', marginBottom: 12 }}>
        <Space>
          <Typography.Title level={5} style={{ margin: 0 }}>{zone.name}</Typography.Title>
          <ItemState item={zone} />
        </Space>
        <Space>
          <Button icon={<PlusOutlined />} onClick={() => setRows(rs => [...rs, { key: Date.now(), name: '', type: 'A', content: '', ttl: 3600 }])}>Thêm bản ghi</Button>
          {dirty && <Button onClick={() => setRows(initial)}>Hủy thay đổi</Button>}
          <Button type="primary" disabled={!dirty} loading={saving} onClick={save}>Lưu DNS</Button>
          <Popconfirm title="Xóa zone?" description="Tên miền sẽ ngừng phân giải trên máy chủ này." okText="Xóa" okButtonProps={{ danger: true }}
            onConfirm={async () => { try { await del(`${base}/dns-zones/${zone.id}`); message.success('Đang xóa zone'); reload() } catch (e) { message.error(errText(e)) } }}>
            <Button danger icon={<DeleteOutlined />} />
          </Popconfirm>
        </Space>
      </Space>
      <Table<Row> rowKey="key" size="small" dataSource={rows} pagination={false} locale={{ emptyText: 'Chưa có bản ghi' }}
        columns={[
          { title: 'Tên', width: 200, render: (_, r) => <Input value={r.name} placeholder="@" suffix={<Typography.Text type="secondary" style={{ fontSize: 11 }}>.{zone.name}</Typography.Text>}
            onChange={e => set(r.key, { name: e.target.value })} /> },
          { title: 'Loại', width: 110, render: (_, r) => <Select value={r.type} style={{ width: '100%' }} onChange={type => set(r.key, { type })}
            options={RECORD_TYPES.map(t => ({ value: t, label: <Tag color={TYPE_COLOR[t]} bordered={false}>{t}</Tag> }))} /> },
          { title: 'Giá trị', render: (_, r) => <Input value={r.content} onChange={e => set(r.key, { content: e.target.value })}
            placeholder={PLACEHOLDER[r.type]} /> },
          { title: 'Ưu tiên', width: 90, render: (_, r) => (r.type === 'MX' || r.type === 'SRV')
            ? <InputNumber min={0} max={65535} value={r.priority ?? 10} onChange={v => set(r.key, { priority: v ?? 10 })} style={{ width: '100%' }} /> : null },
          { title: 'TTL', width: 120, render: (_, r) => <Select value={r.ttl} style={{ width: '100%' }} onChange={ttl => set(r.key, { ttl })}
            options={[300, 1800, 3600, 14400, 86400].map(t => ({ value: t, label: t >= 3600 ? `${t / 3600} giờ` : `${t / 60} phút` }))} /> },
          { title: '', width: 48, render: (_, r) => <Button type="text" danger icon={<DeleteOutlined />} onClick={() => setRows(rs => rs.filter(x => x.key !== r.key))} /> },
        ]} />
    </>
  )
}

const PLACEHOLDER: Record<string, string> = {
  A: '203.0.113.10', AAAA: '2001:db8::10', CNAME: '@ hoặc ten.mien.khac.', MX: 'mail hoặc mx.google.com.',
  TXT: 'v=spf1 mx -all', SRV: '5 5060 sip', CAA: '0 issue "letsencrypt.org"', NS: 'ns1.nhacungcap.vn.',
}

/* ---------------- FTP ---------------- */

function FtpTab({ base, detail, reload, items, sites }: TabProps<FtpProps> & { sites: ServiceItem<SiteProps>[] }) {
  const { message, modal } = App.useApp()
  const [creating, setCreating] = useState(false)
  const [pwFor, setPwFor] = useState<ServiceItem<FtpProps>>()
  const [form] = Form.useForm()
  const [pwForm] = Form.useForm()
  const prefix = `${detail.systemUser}_`
  const host = detail.serverIp ?? detail.serverName ?? ''

  const showCreds = (user: string, password: string, folder?: string) => modal.success({
    title: 'Thông tin FTP',
    content: <Descriptions column={1} size="small" items={[
      { label: 'Máy chủ', children: <Typography.Text code copyable>{host}</Typography.Text> },
      { label: 'Cổng', children: <Typography.Text code>21</Typography.Text> },
      { label: 'Người dùng', children: <Typography.Text code copyable>{user}</Typography.Text> },
      { label: 'Mật khẩu', children: <Typography.Text code copyable>{password}</Typography.Text> },
      { label: 'Thư mục', children: <Typography.Text code>/{folder ?? ''}</Typography.Text> },
    ]} />,
  })

  return (
    <>
      <Toolbar hint="Tài khoản FTP bị giới hạn trong thư mục được chọn của gói."
        action={<Button type="primary" icon={<PlusOutlined />} disabled={!canAdd(detail, 'ftp.accounts')}
          onClick={() => { form.setFieldsValue({ password: genPassword(), folder: sites[0]?.name }); setCreating(true) }}>Thêm tài khoản FTP</Button>} />
      <Table rowKey="id" dataSource={items} pagination={false} locale={{ emptyText: <Empty description="Chưa có tài khoản FTP" /> }}
        columns={[
          { title: 'Tài khoản', render: (_, f) => <Space><FolderOpenOutlined style={{ color: '#f59e0b' }} /><Typography.Text strong copyable>{f.name}</Typography.Text></Space> },
          { title: 'Thư mục', render: (_, f) => <Typography.Text code>/{f.properties.folder ?? ''}</Typography.Text> },
          { title: 'Máy chủ', render: () => <Typography.Text type="secondary">{host}:21</Typography.Text> },
          { title: 'Trạng thái', render: (_, f) => <ItemState item={f} />, width: 130 },
          { title: '', width: 120, align: 'right', render: (_, f) => (
            <Space>
              <Tooltip title="Đổi mật khẩu"><Button size="small" icon={<KeyOutlined />} disabled={f.status !== 'Active'}
                onClick={() => { pwForm.setFieldsValue({ password: genPassword() }); setPwFor(f) }} /></Tooltip>
              <Popconfirm title="Xóa tài khoản FTP?" description="Tệp tin vẫn được giữ lại." okText="Xóa" okButtonProps={{ danger: true }}
                onConfirm={async () => { try { await del(`${base}/ftp-accounts/${f.id}`); message.success('Đang xóa tài khoản'); reload() } catch (e) { message.error(errText(e)) } }}>
                <Button size="small" danger icon={<DeleteOutlined />} disabled={f.status === 'Deleting'} />
              </Popconfirm>
            </Space>) },
        ]} />

      <Modal title="Thêm tài khoản FTP" open={creating} onCancel={() => setCreating(false)} onOk={() => form.submit()} okText="Tạo tài khoản">
        <Form form={form} layout="vertical" onFinish={async v => {
          try {
            const item = await post<ServiceItem<FtpProps>>(`${base}/ftp-accounts`, { ...v, folder: v.folder || null })
            setCreating(false); form.resetFields(); reload()
            showCreds(item.name, v.password, item.properties.folder)
          } catch (e) { message.error(errText(e)) }
        }}>
          <Form.Item name="name" label="Tên đăng nhập" rules={[{ required: true, message: 'Nhập tên' }]}>
            <Input addonBefore={prefix} placeholder="dev" />
          </Form.Item>
          <Form.Item name="folder" label="Thư mục" extra="Để trống để truy cập toàn bộ gói">
            <Select allowClear placeholder="Toàn bộ gói" options={sites.map(s => ({ value: s.name, label: `/${s.name}` }))} />
          </Form.Item>
          <PasswordField />
        </Form>
      </Modal>

      <Modal title={`Đổi mật khẩu ${pwFor?.name ?? ''}`} open={!!pwFor} onCancel={() => setPwFor(undefined)} onOk={() => pwForm.submit()} okText="Đổi mật khẩu">
        <Form form={pwForm} layout="vertical" onFinish={async v => {
          try {
            await post(`${base}/ftp-accounts/${pwFor!.id}/password`, v)
            const f = pwFor!; setPwFor(undefined); reload()
            showCreds(f.name, v.password, f.properties.folder)
          } catch (e) { message.error(errText(e)) }
        }}><PasswordField /></Form>
      </Modal>
    </>
  )
}

/* ---------------- shared bits ---------------- */

function Toolbar({ hint, action }: { hint: React.ReactNode; action: React.ReactNode }) {
  return (
    <Space style={{ width: '100%', justifyContent: 'space-between', marginBottom: 16 }} wrap>
      <Typography.Text type="secondary">{hint}</Typography.Text>
      {action}
    </Space>
  )
}

function PasswordField() {
  const form = Form.useFormInstance()
  return (
    <Form.Item label="Mật khẩu" required>
      <Space.Compact style={{ width: '100%' }}>
        <Form.Item name="password" noStyle rules={[
          { required: true, message: 'Nhập mật khẩu' },
          { min: 10, message: 'Tối thiểu 10 ký tự' },
          { pattern: /^[^'"\\`\s]+$/, message: 'Không dùng dấu nháy, \\ hoặc khoảng trắng' },
        ]}>
          <Input.Password />
        </Form.Item>
        <Tooltip title="Tạo mật khẩu ngẫu nhiên">
          <Button icon={<ThunderboltOutlined />} onClick={() => form.setFieldsValue({ password: genPassword() })} />
        </Tooltip>
      </Space.Compact>
    </Form.Item>
  )
}
