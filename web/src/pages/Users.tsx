import { useEffect, useMemo, useState } from 'react'
import { App, Avatar, Button, Card, Form, Input, Modal, Segmented, Select, Space, Table, Tag, Typography } from 'antd'
import { PlusOutlined, SearchOutlined, UserOutlined } from '@ant-design/icons'
import { api, post, type Role, type User } from '../api'
import { ROLE_COLOR, ROLE_LABEL } from '../Shell'

export function UsersPage({ me }: { me: User }) {
  const { message } = App.useApp()
  const [users, setUsers] = useState<User[]>([])
  const [loading, setLoading] = useState(true)
  const [open, setOpen] = useState(false)
  const [filter, setFilter] = useState<'all' | Role>('all')
  const [q, setQ] = useState('')
  const [form] = Form.useForm()

  const load = () => api<User[]>('/api/users').then(setUsers).finally(() => setLoading(false))
  useEffect(() => { load() }, [])

  const byId = useMemo(() => new Map(users.map(u => [u.id, u])), [users])
  const owners = users.filter(u => u.role !== 'Customer')
  const shown = users.filter(u => (filter === 'all' || u.role === filter) && (!q || u.username.includes(q.toLowerCase()) || u.email?.toLowerCase().includes(q.toLowerCase())))

  async function create(v: { username: string; password: string; email?: string; role: Role; parentId?: string }) {
    try {
      await post('/api/users', { ...v, email: v.email || null, parentId: v.parentId || null })
      message.success(`Đã tạo ${v.username}`)
      setOpen(false)
      form.resetFields()
      load()
    } catch (e) { message.error((e as Error).message) }
  }

  return (
    <>
      <div className="page-head">
        <Typography.Title level={2}>Người dùng</Typography.Title>
        <Button type="primary" icon={<PlusOutlined />} onClick={() => setOpen(true)}>Tạo người dùng</Button>
      </div>
      <Card styles={{ body: { padding: 0 } }} title={
        <Space wrap>
          <Segmented value={filter} onChange={v => setFilter(v as typeof filter)} options={[
            { value: 'all', label: `Tất cả (${users.length})` },
            ...(['Reseller', 'Customer'] as Role[]).map(r => ({ value: r, label: `${ROLE_LABEL[r]} (${users.filter(u => u.role === r).length})` })),
          ]} />
          <Input prefix={<SearchOutlined />} placeholder="Tìm theo tên hoặc email" allowClear value={q} onChange={e => setQ(e.target.value)} style={{ width: 260 }} />
        </Space>
      }>
        <Table rowKey="id" loading={loading} dataSource={shown} columns={[
          { title: 'Người dùng', render: (_, u) => <Space><Avatar size="small" icon={<UserOutlined />} style={{ background: u.role === 'Customer' ? '#16a34a' : '#2563eb' }} /><div><b>{u.username}</b><br /><Typography.Text type="secondary">{u.email ?? 'chưa có email'}</Typography.Text></div></Space> },
          { title: 'Vai trò', dataIndex: 'role', render: (r: Role) => <Tag color={ROLE_COLOR[r]}>{ROLE_LABEL[r]}</Tag> },
          { title: 'Thuộc', dataIndex: 'parentId', render: id => id ? byId.get(id)?.username ?? '–' : '–' },
          { title: 'Trạng thái', dataIndex: 'isActive', render: a => a ? <Tag color="success">Hoạt động</Tag> : <Tag>Đã khóa</Tag> },
          { title: 'Ngày tạo', dataIndex: 'createdAt', render: d => new Date(d).toLocaleDateString('vi-VN') },
        ]} />
      </Card>

      <Modal title="Tạo người dùng" open={open} onCancel={() => setOpen(false)} onOk={() => form.submit()} okText="Tạo">
        <Form form={form} layout="vertical" onFinish={create} initialValues={{ role: 'Customer' }}>
          <Form.Item name="role" label="Vai trò">
            <Segmented block options={[
              { value: 'Customer', label: 'Khách hàng' }, { value: 'Reseller', label: 'Đại lý' },
              ...(me.role === 'Admin' ? [{ value: 'Admin', label: 'Quản trị' }] : []),
            ]} />
          </Form.Item>
          <Form.Item name="username" label="Tên đăng nhập" rules={[{ required: true, pattern: /^[a-z][a-z0-9_.-]{2,31}$/, message: '3-32 ký tự thường, số, . _ -, bắt đầu bằng chữ' }]}>
            <Input />
          </Form.Item>
          <Form.Item name="password" label="Mật khẩu" rules={[{ required: true, min: 10, message: 'Ít nhất 10 ký tự' }]}>
            <Input.Password />
          </Form.Item>
          <Form.Item name="email" label="Email" rules={[{ type: 'email', message: 'Email không hợp lệ' }]}>
            <Input />
          </Form.Item>
          <Form.Item name="parentId" label="Thuộc đại lý" extra="Để trống: thuộc về bạn">
            <Select allowClear options={owners.filter(o => o.id !== me.id).map(o => ({ value: o.id, label: `${o.username} (${ROLE_LABEL[o.role]})` }))} />
          </Form.Item>
        </Form>
      </Modal>
    </>
  )
}
