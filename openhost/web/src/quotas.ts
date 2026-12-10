export const QUOTAS: { key: string; label: string; unit?: string }[] = [
  { key: 'web.sites', label: 'Website' },
  { key: 'web.domains', label: 'Tên miền' },
  { key: 'db.mysql.databases', label: 'Database MySQL' },
  { key: 'db.mssql.databases', label: 'Database SQL Server' },
  { key: 'dns.zones', label: 'DNS zone' },
  { key: 'ftp.accounts', label: 'Tài khoản FTP' },
  { key: 'mail.accounts', label: 'Hộp thư' },
  { key: 'disk.mb', label: 'Dung lượng', unit: 'MB' },
  { key: 'bandwidth.mb', label: 'Băng thông', unit: 'MB' },
]
export const quotaLabel = (key: string) => QUOTAS.find(q => q.key === key)?.label ?? key
export const limitText = (limit: number, unit?: string) =>
  limit === -1 ? 'Không giới hạn' : limit === 0 ? 'Tắt' : `${limit.toLocaleString('vi-VN')}${unit ? ' ' + unit : ''}`
