import { useEffect, useState } from 'react'
import { api, post, type Plan } from './api'

const QUOTAS: [string, string][] = [
  ['web.sites', 'Website'], ['web.domains', 'Tên miền'], ['db.mysql.databases', 'MySQL DB'], ['db.mssql.databases', 'MSSQL DB'],
  ['dns.zones', 'DNS zone'], ['ftp.accounts', 'Tài khoản FTP'], ['mail.accounts', 'Hộp thư'], ['disk.mb', 'Dung lượng (MB)'], ['bandwidth.mb', 'Băng thông (MB)'],
]

export function PlansPage() {
  const [plans, setPlans] = useState<Plan[]>([])
  const [name, setName] = useState('')
  const [limits, setLimits] = useState<Record<string, string>>({ 'web.sites': '1', 'db.mysql.databases': '1', 'disk.mb': '1024' })
  const [error, setError] = useState<string>()

  const load = () => api<Plan[]>('/api/plans').then(setPlans).catch(e => setError(e.message))
  useEffect(() => { load() }, [])

  async function add(e: React.FormEvent) {
    e.preventDefault()
    setError(undefined)
    const quotas = Object.entries(limits).filter(([, v]) => v !== '').map(([key, v]) => ({ key, limit: Number(v) }))
    try {
      await post('/api/plans', { name, quotas })
      setName('')
      load()
    } catch (err) { setError((err as Error).message) }
  }

  const label = (limit: number) => (limit === -1 ? 'Không giới hạn' : String(limit))
  return (
    <section>
      <h2>Gói hosting</h2>
      <form className="card" onSubmit={add}>
        <input placeholder="Tên gói, ví dụ Basic" value={name} onChange={e => setName(e.target.value)} required />
        <div className="grid">
          {QUOTAS.map(([key, text]) => (
            <label key={key}>{text}
              <input type="number" min={-1} placeholder="tắt" value={limits[key] ?? ''} onChange={e => setLimits({ ...limits, [key]: e.target.value })} />
            </label>
          ))}
        </div>
        <p className="muted">-1 = không giới hạn, để trống = không có trong gói.</p>
        <button type="submit">Tạo gói</button>
      </form>
      {error && <p className="error">{error}</p>}
      <table>
        <thead><tr><th>Tên</th><th>Giới hạn</th></tr></thead>
        <tbody>
          {plans.map(p => (
            <tr key={p.id}><td>{p.name}</td><td>{p.quotas.map(q => `${QUOTAS.find(x => x[0] === q.key)?.[1] ?? q.key}: ${label(q.limit)}`).join(' · ')}</td></tr>
          ))}
        </tbody>
      </table>
    </section>
  )
}
