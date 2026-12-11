import { useEffect, useState } from 'react'
import { Button, Card, Col, Empty, Flex, List, Progress, Row, Statistic, Steps, Table, Typography } from 'antd'
import { AppstoreOutlined, CloudServerOutlined, GiftOutlined, TeamOutlined } from '@ant-design/icons'
import { api, type Job, type Package, type Plan, type Server, type User } from '../api'
import type { PageKey } from '../Shell'
import { JobStatus, OsIcon, ServerStatus, ago, pct } from './common'

export function DashboardPage({ go }: { go: (p: PageKey) => void }) {
  const [servers, setServers] = useState<Server[]>([])
  const [users, setUsers] = useState<User[]>([])
  const [plans, setPlans] = useState<Plan[]>([])
  const [packages, setPackages] = useState<Package[]>([])
  const [jobs, setJobs] = useState<Job[]>([])
  const [loading, setLoading] = useState(true)

  const load = () => Promise.all([
    api<Server[]>('/api/servers').then(setServers),
    api<User[]>('/api/users').then(setUsers),
    api<Plan[]>('/api/plans').then(setPlans),
    api<Package[]>('/api/packages').then(setPackages),
    api<Job[]>('/api/jobs?take=8').then(setJobs),
  ]).finally(() => setLoading(false))
  useEffect(() => { load(); const t = setInterval(load, 15000); return () => clearInterval(t) }, [])

  const online = servers.filter(s => s.status === 'Online').length
  const serverName = (id: string) => servers.find(s => s.id === id)?.name ?? id.slice(0, 8)
  const stat = (title: string, value: number, icon: React.ReactNode, color: string, suffix?: string, page?: PageKey) => (
    <Card hoverable={!!page} onClick={() => page && go(page)} loading={loading}>
      <Flex justify="space-between" align="center">
        <Statistic title={title} value={value} suffix={suffix} />
        <div style={{ fontSize: 28, color, background: color + '1a', borderRadius: 12, width: 56, height: 56, display: 'grid', placeItems: 'center' }}>{icon}</div>
      </Flex>
    </Card>
  )

  return (
    <>
      <div className="page-head"><Typography.Title level={2}>Tổng quan</Typography.Title></div>
      <Row gutter={[16, 16]}>
        <Col xs={24} sm={12} xl={6}>{stat('Máy chủ trực tuyến', online, <CloudServerOutlined />, '#2563eb', `/ ${servers.length}`, 'servers')}</Col>
        <Col xs={24} sm={12} xl={6}>{stat('Người dùng', users.length, <TeamOutlined />, '#16a34a', undefined, 'users')}</Col>
        <Col xs={24} sm={12} xl={6}>{stat('Gói hosting', plans.length, <AppstoreOutlined />, '#9333ea', undefined, 'plans')}</Col>
        <Col xs={24} sm={12} xl={6}>{stat('Gói đã cấp', packages.length, <GiftOutlined />, '#ea580c', undefined, 'packages')}</Col>
      </Row>

      {!loading && servers.length === 0 && (
        <Card style={{ marginTop: 16 }} title="Bắt đầu">
          <Steps direction="vertical" current={0} items={[
            { title: 'Thêm máy chủ', description: 'Vào Máy chủ, bấm Thêm máy chủ và chạy lệnh cài agent trên máy Linux hoặc Windows.' },
            { title: 'Tạo gói hosting', description: 'Đặt giới hạn website, database, dung lượng cho từng gói.' },
            { title: 'Tạo đại lý và khách hàng', description: 'Cấp gói cho khách hàng; họ tự quản lý dịch vụ trong giới hạn gói.' },
          ]} />
          <Button type="primary" onClick={() => go('servers')}>Thêm máy chủ đầu tiên</Button>
        </Card>
      )}

      <Row gutter={[16, 16]} style={{ marginTop: 16 }}>
        <Col xs={24} xl={10}>
          <Card title="Tình trạng máy chủ" extra={<a onClick={() => go('servers')}>Xem tất cả</a>} loading={loading}>
            {servers.length === 0 ? <Empty description="Chưa có máy chủ" /> : (
              <List dataSource={servers.slice(0, 6)} renderItem={s => (
                <List.Item>
                  <Flex vertical gap={6} style={{ width: '100%' }}>
                    <Flex justify="space-between">
                      <span><OsIcon os={s.os} /> <b>{s.name}</b></span>
                      <ServerStatus s={s.status} />
                    </Flex>
                    {s.status === 'Online' ? (
                      <Row gutter={12}>
                        <Col span={8}><Typography.Text type="secondary">CPU</Typography.Text><Progress percent={Math.round(s.cpuPercent ?? 0)} size="small" /></Col>
                        <Col span={8}><Typography.Text type="secondary">RAM</Typography.Text><Progress percent={pct(s.memoryUsedBytes, s.memoryTotalBytes)} size="small" /></Col>
                        <Col span={8}><Typography.Text type="secondary">Ổ đĩa</Typography.Text><Progress percent={pct((s.diskTotalBytes ?? 0) - (s.diskFreeBytes ?? 0), s.diskTotalBytes)} size="small" /></Col>
                      </Row>
                    ) : <Typography.Text type="secondary">Lần cuối thấy: {ago(s.lastSeenAt)}</Typography.Text>}
                  </Flex>
                </List.Item>
              )} />
            )}
          </Card>
        </Col>
        <Col xs={24} xl={14}>
          <Card title="Tác vụ gần đây" loading={loading}>
            <Table size="small" rowKey="id" pagination={false} dataSource={jobs} locale={{ emptyText: 'Chưa có tác vụ nào' }} columns={[
              { title: 'Tác vụ', dataIndex: 'type', render: t => <Typography.Text code>{t}</Typography.Text> },
              { title: 'Máy chủ', dataIndex: 'serverId', render: serverName },
              { title: 'Trạng thái', dataIndex: 'status', render: s => <JobStatus s={s} /> },
              { title: 'Thời gian', dataIndex: 'createdAt', render: ago },
            ]} />
          </Card>
        </Col>
      </Row>
    </>
  )
}
