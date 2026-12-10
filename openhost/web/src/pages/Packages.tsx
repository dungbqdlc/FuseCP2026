import { useEffect, useState } from 'react'
import { App, Button, Card, Drawer, Empty, Form, Input, Modal, Progress, Select, Space, Table, Tag, Typography } from 'antd'
import { PlusOutlined } from '@ant-design/icons'
import { api, post, type Package, type Plan, type QuotaUsage, type User } from '../api'
import { QUOTAS, limitText, quotaLabel } from '../quotas'

const STATUS = { Active: ['success', 'Hoạt động'], Suspended: ['warning', 'Tạm khóa'], Cancelled: ['default', 'Đã hủy'] } as const

export function PackagesPage({ me }: { me: User }) {
  const { message } = App.useApp()
  const isSeller = me.role !== 'Customer'
  const [packages, setPackages] = useState<Package[]>([])
  const [plans, setPlans] = useState<Plan[]>([])
  const [users, setUsers] = useState<User[]>([])
  const [loading, setLoading] = useState(true)
  const [open, setOpen] = useState(false)
  const [detail, setDetail] = useState<Package>()
  const [usage, setUsage] = useState<QuotaUsage[]>()
  const [form] = Form.useForm()

  const load = () => api<Package[]>('/api/packages').then(setPackages).finally(() => setLoading(false))
  useEffect(() => {
    load()
    if (isSeller) { api<Plan[]>('/api/plans').then(setPlans); api<User[]>('/api/users').then(setUsers) }
  }, [])
  useEffect(() => { setUsage(undefined); if (detail) api<QuotaUsage[]>(`/api/packages/${detail.id}/quotas`).then(setUsage) }, [detail])

  async function create(v: { name: string; customerId: string; planId: string }) {
    try {
      await post('/api/packages', v)
      message.success('Đã cấp gói')
      setOpen(false)
      form.resetFields()
      load()
    } catch (e) { message.error((e as Error).message) }
  }

  const userName = (id: string) => users.find(u => u.id === id)?.username ?? (id === me.id ? me.username : '–')
  const planName = (id: string) => plans.find(p => p.id === id)?.name ?? '–'

  return (
    <>
      <div className="page-head">
        <Typography.Title level={2}>{isSeller ? 'Gói đã cấp' : 'Gói của tôi'}</Typography.Title>
        {isSeller && <Button type="primary" icon={<PlusOutlined />} onClick={() => setOpen(true)}>Cấp gói cho khách</Button>}
      </div>
      <Card styles={{ body: { padding: 0 } }}>
        <Table rowKey="id" loading={loading} dataSource={packages} onRow={p => ({ onClick: () => setDetail(p), style: { cursor: 'pointer' } })}
          locale={{ emptyText: <Empty description="Chưa có gói nào" /> }}
          columns={[
            { title: 'Tên gói', dataIndex: 'name', render: n => <b>{n}</b> },
            ...(isSeller ? [
              { title: 'Khách hàng', dataIndex: 'customerId', render: userName },
              { title: 'Gói hosting', dataIndex: 'planId', render: planName },
            ] : []),
            { title: 'Trạng thái', dataIndex: 'status', render: (s: Package['status']) => <Tag color={STATUS[s][0]}>{STATUS[s][1]}</Tag> },
            { title: 'Ngày cấp', dataIndex: 'createdAt', render: d => new Date(d).toLocaleDateString('vi-VN') },
          ]} />
      </Card>

      <Modal title="Cấp gói cho khách hàng" open={open} onCancel={() => setOpen(false)} onOk={() => form.submit()} okText="Cấp gói">
        <Form form={form} layout="vertical" onFinish={create}>
          <Form.Item name="customerId" label="Khách hàng" rules={[{ required: true, message: 'Chọn khách hàng' }]}>
            <Select showSearch optionFilterProp="label" options={users.filter(u => u.role === 'Customer').map(u => ({ value: u.id, label: u.username }))} />
          </Form.Item>
          <Form.Item name="planId" label="Gói hosting" rules={[{ required: true, message: 'Chọn gói' }]}>
            <Select options={plans.filter(p => me.role === 'Admin' || p.ownerId === me.id).map(p => ({ value: p.id, label: p.name }))} />
          </Form.Item>
          <Form.Item name="name" label="Tên hiển thị" rules={[{ required: true, message: 'Nhập tên' }]} extra="Ví dụ: tên miền chính của khách">
            <Input />
          </Form.Item>
        </Form>
      </Modal>

      <Drawer open={!!detail} onClose={() => setDetail(undefined)} width={480} title={detail?.name}>
        <Typography.Title level={5}>Mức sử dụng</Typography.Title>
        <Space direction="vertical" style={{ width: '100%' }} size="middle">
          {usage?.length === 0 && <Empty description="Gói chưa có giới hạn nào" />}
          {usage?.map(u => {
            const unit = QUOTAS.find(q => q.key === u.key)?.unit
            const percent = u.limit > 0 ? Math.round((u.used / u.limit) * 100) : 0
            return (
              <div key={u.key}>
                <Space style={{ width: '100%', justifyContent: 'space-between' }}>
                  <span>{quotaLabel(u.key)}</span>
                  <Typography.Text type="secondary">{u.used.toLocaleString('vi-VN')} / {limitText(u.limit, unit)}</Typography.Text>
                </Space>
                <Progress percent={u.limit === -1 ? 0 : percent} showInfo={u.limit !== -1} status={percent >= 100 ? 'exception' : 'normal'} size="small" />
              </div>
            )
          })}
        </Space>
        <Typography.Paragraph type="secondary" style={{ marginTop: 24 }}>
          Website, database, DNS và FTP sẽ được tạo từ đây ở Giai đoạn 1.
        </Typography.Paragraph>
      </Drawer>
    </>
  )
}
