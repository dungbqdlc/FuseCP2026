import { useEffect, useState } from 'react'
import { App, Button, Card, Col, Empty, Form, Input, InputNumber, List, Modal, Row, Select, Space, Tag, Typography } from 'antd'
import { AppstoreOutlined, PlusOutlined } from '@ant-design/icons'
import { api, post, type Plan, type Server, type User } from '../api'
import { QUOTAS, limitText } from '../quotas'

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

  async function create(v: { name: string; serverId?: string; limits: Record<string, number | null> }) {
    const quotas = Object.entries(v.limits ?? {}).filter(([, l]) => l != null).map(([key, limit]) => ({ key, limit }))
    try {
      await post('/api/plans', { name: v.name, serverId: v.serverId ?? null, quotas })
      message.success('Đã tạo gói')
      setOpen(false)
      form.resetFields()
      load()
    } catch (e) { message.error((e as Error).message) }
  }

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
              extra={p.serverId && <Tag color="blue">{servers.find(s => s.id === p.serverId)?.name ?? 'Có máy chủ'}</Tag>}>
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
            <Form.Item name="serverId" label="Đặt trên máy chủ">
              <Select allowClear placeholder="Chọn sau" options={servers.map(s => ({ value: s.id, label: s.name }))} />
            </Form.Item>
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
