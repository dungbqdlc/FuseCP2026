import { useState } from 'react'
import { Alert, Button, Card, Form, Input, Typography } from 'antd'
import { LockOutlined, UserOutlined } from '@ant-design/icons'
import { auth, post } from '../api'

export function LoginPage({ onLogin }: { onLogin: () => void }) {
  const [error, setError] = useState<string>()
  const [loading, setLoading] = useState(false)

  async function submit(v: { username: string; password: string }) {
    setError(undefined)
    setLoading(true)
    try {
      const res = await post<{ accessToken: string }>('/api/auth/login', v)
      auth.set(res.accessToken)
      onLogin()
    } catch {
      setError('Sai tên đăng nhập hoặc mật khẩu.')
    } finally { setLoading(false) }
  }

  return (
    <div className="login-bg">
      <div className="login-hero">
        <div className="brand" style={{ padding: 0 }}><div className="brand-logo">⛁</div>OpenHost Panel</div>
        <h1>Quản lý hosting Linux và Windows trên một bảng điều khiển</h1>
        <ul>
          <li>Website, database, DNS, FTP cho khách hàng và đại lý</li>
          <li>Gói hosting với quota rõ ràng</li>
          <li>Agent an toàn: kết nối mTLS, không mở cổng trên máy chủ</li>
        </ul>
      </div>
      <div className="login-form">
        <Card style={{ width: 380 }} variant="borderless">
          <Typography.Title level={3}>Đăng nhập</Typography.Title>
          <Typography.Paragraph type="secondary">Dùng tài khoản quản trị, đại lý hoặc khách hàng.</Typography.Paragraph>
          {error && <Alert type="error" message={error} showIcon style={{ marginBottom: 16 }} />}
          <Form layout="vertical" onFinish={submit} requiredMark={false}>
            <Form.Item name="username" label="Tên đăng nhập" rules={[{ required: true, message: 'Nhập tên đăng nhập' }]}>
              <Input size="large" prefix={<UserOutlined />} autoFocus />
            </Form.Item>
            <Form.Item name="password" label="Mật khẩu" rules={[{ required: true, message: 'Nhập mật khẩu' }]}>
              <Input.Password size="large" prefix={<LockOutlined />} />
            </Form.Item>
            <Button type="primary" htmlType="submit" size="large" block loading={loading}>Đăng nhập</Button>
          </Form>
        </Card>
      </div>
    </div>
  )
}
