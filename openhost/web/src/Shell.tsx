import { useState } from 'react'
import { Avatar, Breadcrumb, Dropdown, Layout, Menu, Space, Tag, Typography } from 'antd'
import {
  AppstoreOutlined, CloudServerOutlined, DashboardOutlined, GiftOutlined, LogoutOutlined, TeamOutlined, UserOutlined,
} from '@ant-design/icons'
import type { User } from './api'
import { DashboardPage } from './pages/Dashboard'
import { ServersPage } from './pages/Servers'
import { UsersPage } from './pages/Users'
import { PlansPage } from './pages/Plans'
import { PackagesPage } from './pages/Packages'

export type PageKey = 'dashboard' | 'servers' | 'users' | 'plans' | 'packages'

const ROLE_LABEL = { Admin: 'Quản trị', Reseller: 'Đại lý', Customer: 'Khách hàng' } as const
const ROLE_COLOR = { Admin: 'red', Reseller: 'blue', Customer: 'green' } as const

export function Shell({ me, onLogout }: { me: User; onLogout: () => void }) {
  const isAdmin = me.role === 'Admin'
  const isSeller = me.role !== 'Customer'
  const [page, setPage] = useState<PageKey>(isAdmin ? 'dashboard' : isSeller ? 'users' : 'packages')
  const [collapsed, setCollapsed] = useState(false)

  const items = [
    isAdmin && { key: 'dashboard', icon: <DashboardOutlined />, label: 'Tổng quan' },
    isAdmin && { key: 'servers', icon: <CloudServerOutlined />, label: 'Máy chủ' },
    isSeller && { key: 'users', icon: <TeamOutlined />, label: 'Người dùng' },
    isSeller && { key: 'plans', icon: <AppstoreOutlined />, label: 'Gói hosting' },
    { key: 'packages', icon: <GiftOutlined />, label: isSeller ? 'Gói đã cấp' : 'Gói của tôi' },
  ].filter(Boolean) as { key: PageKey; icon: React.ReactNode; label: string }[]
  const current = items.find(i => i.key === page)

  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Layout.Sider collapsible collapsed={collapsed} onCollapse={setCollapsed} width={232}>
        <div className="brand"><div className="brand-logo">⛁</div>{!collapsed && 'OpenHost'}</div>
        <Menu theme="dark" mode="inline" selectedKeys={[page]} items={items} onClick={e => setPage(e.key as PageKey)} />
      </Layout.Sider>
      <Layout>
        <Layout.Header style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', padding: '0 24px', borderBottom: '1px solid #e2e8f0' }}>
          <Breadcrumb items={[{ title: 'OpenHost' }, { title: current?.label }]} />
          <Dropdown menu={{ items: [{ key: 'logout', icon: <LogoutOutlined />, label: 'Đăng xuất', onClick: onLogout }] }}>
            <Space style={{ cursor: 'pointer' }}>
              <Avatar style={{ background: '#2563eb' }} icon={<UserOutlined />} />
              <Typography.Text strong>{me.username}</Typography.Text>
              <Tag color={ROLE_COLOR[me.role]}>{ROLE_LABEL[me.role]}</Tag>
            </Space>
          </Dropdown>
        </Layout.Header>
        <Layout.Content style={{ padding: 24 }}>
          {page === 'dashboard' && <DashboardPage go={setPage} />}
          {page === 'servers' && <ServersPage />}
          {page === 'users' && <UsersPage me={me} />}
          {page === 'plans' && <PlansPage me={me} />}
          {page === 'packages' && <PackagesPage me={me} />}
        </Layout.Content>
      </Layout>
    </Layout>
  )
}

export { ROLE_LABEL, ROLE_COLOR }
