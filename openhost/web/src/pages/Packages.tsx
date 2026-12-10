import { useEffect, useState } from 'react'
import { App, Button, Card, Empty, Form, Input, Modal, Select, Table, Tag, Typography } from 'antd'
import { PlusOutlined } from '@ant-design/icons'
import { api, post, type Package, type Plan, type User } from '../api'
import { PackageView } from './PackageView'

const STATUS = { Active: ['success', 'Hoạt động'], Suspended: ['warning', 'Tạm khóa'], Cancelled: ['default', 'Đã hủy'] } as const

export function PackagesPage({ me }: { me: User }) {
  const { message } = App.useApp()
  const isSeller = me.role !== 'Customer'
  const [packages, setPackages] = useState<Package[]>([])
  const [plans, setPlans] = useState<Plan[]>([])
  const [users, setUsers] = useState<User[]>([])
  const [loading, setLoading] = useState(true)
  const [open, setOpen] = useState(false)
  const [openId, setOpenId] = useState<string>()
  const [form] = Form.useForm()

  const load = () => api<Package[]>('/api/packages').then(ps => {
    setPackages(ps)
    // A customer with a single package goes straight to it.
    if (!isSeller && ps.length === 1 && openId === undefined) setOpenId(ps[0].id)
  }).finally(() => setLoading(false))
  useEffect(() => {
    load()
    if (isSeller) { api<Plan[]>('/api/plans').then(setPlans); api<User[]>('/api/users').then(setUsers) }
  }, [])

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

  if (openId) return <PackageView packageId={openId} onBack={() => { setOpenId(''); load() }} />

  return (
    <>
      <div className="page-head">
        <Typography.Title level={2}>{isSeller ? 'Gói đã cấp' : 'Gói của tôi'}</Typography.Title>
        {isSeller && <Button type="primary" icon={<PlusOutlined />} onClick={() => setOpen(true)}>Cấp gói cho khách</Button>}
      </div>
      <Card styles={{ body: { padding: 0 } }}>
        <Table rowKey="id" loading={loading} dataSource={packages} onRow={p => ({ onClick: () => setOpenId(p.id), style: { cursor: 'pointer' } })}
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

    </>
  )
}
