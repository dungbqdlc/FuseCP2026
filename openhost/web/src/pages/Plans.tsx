import { useEffect, useState } from 'react'
import { Alert, App, Button, Card, Col, Collapse, Empty, Form, Input, InputNumber, List, Modal, Row, Select, Space, Tag, Typography } from 'antd'
import { AppstoreOutlined, PlusOutlined } from '@ant-design/icons'
import { api, post, type Plan, type Server, type User } from '../api'
import { QUOTAS, SERVICE_KINDS, limitText } from '../quotas'
import { OsIcon } from './common'

export function PlansPage({ me }: { me: User }) {
  const { message } = App.useApp()
  const [plans, setPlans] = useState<Plan[]>([])
  const [servers, setServers] = useState<Server[]>([])
  const [loading, setLoading] = useState(true)
  const [open, setOpen] = useState(false)
  const [form] = Form.useForm()

  const load = () => api<Plan[]>('/api/plans').then(setPlans).finally(() => setLoading(false))
  useEffect(() => {
    load()
    if (me.role === 'Admin') api<Server[]>('/api/servers').then(setServers)
  }, [])

  async function create(v: { name: string; serverId?: string; limits: Record<string, number | null>; services?: Record<string, string | undefined> }) {
    const quotas = Object.entries(v.limits ?? {}).filter(([, l]) => l != null).map(([key, limit]) => ({ key, limit }))
    // Only kinds placed on a server other than the main one need an entry.
    const services = Object.entries(v.services ?? {}).filter(([, id]) => id && id !== v.serverId).map(([kind, serverId]) => ({ kind, serverId }))
    try {
      await post('/api/plans', { name: v.name, serverId: v.serverId ?? null, quotas, services })
      message.success('Đã tạo gói')
      setOpen(false)
      form.resetFields()
      load()
    } catch (e) { message.error((e as Error).message) }
  }

  const serverName = (id?: string) => servers.find(s => s.id === id)?.name ?? 'Máy chủ'
  // A server can take a role once its agent reported it; servers not connected yet are offered too.
  const serverOptions = (kind?: string) => servers
    .filter(s => !kind || s.roles.includes(kind as Server['roles'][number]) || s.capabilities.length === 0)
    .map(s => ({ value: s.id, label: <Space><OsIcon os={s.os} />{s.name}{s.capabilities.length === 0 && <Typography.Text type="secondary">(chưa kết nối)</Typography.Text>}</Space> }))

  return (
    <>
      <div className="page-head">
        <Typography.Title level={2}>Gói hosting</Typography.Title>
        <Button type="primary" icon={<PlusOutlined />} onClick={() => setOpen(true)}>Tạo gói</Button>
      </div>
      {!loading && plans.length === 0 && <Card><Empty description="Chưa có gói hosting nào" /></Card>}
      <Row gutter={[16, 16]}>
        {plans.map(p => (
          <Col key={p.id} xs={24} md={12} xl={8}>
            <Card title={<Space><AppstoreOutlined style={{ color: '#9333ea' }} />{p.name}</Space>}
              extra={p.serverId && <Tag color="blue">{serverName(p.serverId)}</Tag>}>
              {p.services.length > 0 && (
                <Space size={[4, 4]} wrap style={{ marginBottom: 8 }}>
                  {p.services.map(sv => {
                    const k = SERVICE_KINDS.find(x => x.kind === sv.kind)
                    return <Tag key={sv.kind} color={k?.color} bordered={false}>{k?.label ?? sv.kind} → {serverName(sv.serverId)}</Tag>
                  })}
                </Space>
              )}
              <List size="small" dataSource={QUOTAS.filter(q => p.quotas.some(x => x.key === q.key))} locale={{ emptyText: 'Chưa đặt giới hạn' }}
                renderItem={q => {
                  const limit = p.quotas.find(x => x.key === q.key)!.limit
                  return <List.Item style={{ padding: '6px 0' }}><span>{q.label}</span><b>{limitText(limit, q.unit)}</b></List.Item>
                }} />
            </Card>
          </Col>
        ))}
      </Row>

      <Modal title="Tạo gói hosting" open={open} onCancel={() => setOpen(false)} onOk={() => form.submit()} okText="Tạo" width={640}>
        <Form form={form} layout="vertical" onFinish={create}
          initialValues={{ limits: { 'web.sites': 1, 'web.domains': 3, 'db.mysql.databases': 1, 'dns.zones': 1, 'ftp.accounts': 1, 'disk.mb': 1024, 'bandwidth.mb': 10240 } }}>
          <Form.Item name="name" label="Tên gói" rules={[{ required: true, message: 'Nhập tên gói' }]}><Input placeholder="Ví dụ: Basic, Business" /></Form.Item>
          {me.role === 'Admin' && (
            <>
              <Form.Item name="serverId" label="Máy chủ chính" extra="Chạy mọi dịch vụ không được đặt riêng bên dưới.">
                <Select allowClear placeholder="Chọn sau" options={serverOptions()} />
              </Form.Item>
              <Collapse size="small" style={{ marginBottom: 16 }} items={[{
                key: 'roles',
                label: 'Đặt dịch vụ trên máy chủ riêng (tùy chọn)',
                children: (
                  <>
                    <Alert type="info" showIcon style={{ marginBottom: 12 }}
                      message="Ví dụ: website trên máy web, MySQL trên máy database riêng. User database sẽ chỉ được kết nối từ IP của máy web." />
                    <Row gutter={12}>
                      {SERVICE_KINDS.map(k => (
                        <Col span={12} key={k.kind}>
                          <Form.Item name={['services', k.kind]} label={<Space><Tag color={k.color} bordered={false}>{k.label}</Tag><Typography.Text type="secondary">{k.hint}</Typography.Text></Space>}>
                            <Select allowClear placeholder="Dùng máy chủ chính" options={serverOptions(k.kind)} />
                          </Form.Item>
                        </Col>
                      ))}
                    </Row>
                  </>
                ),
              }]} />
            </>
          )}
          <Typography.Text type="secondary">Giới hạn: -1 là không giới hạn, để trống là không có trong gói.</Typography.Text>
          <Row gutter={12} style={{ marginTop: 12 }}>
            {QUOTAS.map(q => (
              <Col span={12} key={q.key}>
                <Form.Item name={['limits', q.key]} label={q.label}>
                  <InputNumber min={-1} style={{ width: '100%' }} addonAfter={q.unit} placeholder="không có" />
                </Form.Item>
              </Col>
            ))}
          </Row>
        </Form>
      </Modal>
    </>
  )
}
