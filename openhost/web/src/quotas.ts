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

export const SERVICE_KINDS: { kind: 'web' | 'mysql' | 'mssql' | 'dns'; label: string; hint: string; color: string }[] = [
  { kind: 'web', label: 'Web + FTP', hint: 'Website, SSL, FTP', color: 'blue' },
  { kind: 'mysql', label: 'MySQL', hint: 'Database MariaDB/MySQL', color: 'orange' },
  { kind: 'mssql', label: 'SQL Server', hint: 'Database Microsoft SQL Server', color: 'red' },
  { kind: 'dns', label: 'DNS', hint: 'Máy chủ tên miền', color: 'cyan' },
]
export const kindLabel = (k: string) => SERVICE_KINDS.find(x => x.kind === k)?.label ?? k
