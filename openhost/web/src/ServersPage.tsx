import { useEffect, useState } from 'react'
import { api, bytes, post, type EnrollmentToken, type Job, type Server } from './api'

export function ServersPage() {
  const [servers, setServers] = useState<Server[]>([])
  const [name, setName] = useState('')
  const [token, setToken] = useState<{ server: string; data: EnrollmentToken }>()
  const [job, setJob] = useState<Job>()
  const [error, setError] = useState<string>()

  const load = () => api<Server[]>('/api/servers').then(setServers).catch(e => setError(e.message))
  useEffect(() => { load(); const t = setInterval(load, 10000); return () => clearInterval(t) }, [])

  async function add(e: React.FormEvent) {
    e.preventDefault()
    try {
      const s = await post<Server>('/api/servers', { name })
      setName('')
      await load()
      await issueToken(s)
    } catch (err) { setError((err as Error).message) }
  }

  async function issueToken(s: Server) {
    setToken({ server: s.name, data: await post<EnrollmentToken>(`/api/servers/${s.id}/enrollment-token`) })
  }

  async function runInfo(s: Server) {
    let j = await post<Job>(`/api/servers/${s.id}/jobs`, { type: 'system.info' })
    setJob(j)
    for (let i = 0; i < 20 && (j.status === 'Pending' || j.status === 'Running'); i++) {
      await new Promise(r => setTimeout(r, 500))
      j = await api<Job>(`/api/jobs/${j.id}`)
      setJob(j)
    }
  }

  return (
    <section>
      <h2>Máy chủ</h2>
      {error && <p className="error">{error}</p>}
      <form className="inline" onSubmit={add}>
        <input placeholder="Tên máy chủ mới, ví dụ web-01" value={name} onChange={e => setName(e.target.value)} required />
        <button type="submit">Thêm máy chủ</button>
      </form>

      {token && (
        <div className="card">
          <p>Chạy lệnh sau trên <b>{token.server}</b> để cài agent (hết hạn {new Date(token.data.expiresAt).toLocaleString()}):</p>
          <p>Linux (root):</p><pre>{token.data.linuxInstallCommand}</pre>
          <p>Windows (PowerShell quyền Administrator):</p><pre>{token.data.windowsInstallCommand}</pre>
        </div>
      )}

      <table>
        <thead><tr><th>Tên</th><th>Trạng thái</th><th>Hệ điều hành</th><th>CPU</th><th>RAM</th><th>Ổ đĩa trống</th><th>Agent</th><th></th></tr></thead>
        <tbody>
          {servers.map(s => (
            <tr key={s.id}>
              <td>{s.name}<div className="muted">{s.hostname}</div></td>
              <td><span className={`badge ${s.status.toLowerCase()}`}>{s.status}</span></td>
              <td>{s.osDescription ?? '–'}</td>
              <td>{s.cpuPercent != null ? `${s.cpuPercent}%` : '–'}</td>
              <td>{bytes(s.memoryUsedBytes)} / {bytes(s.memoryTotalBytes)}</td>
              <td>{bytes(s.diskFreeBytes)}</td>
              <td>{s.agentVersion ?? '–'}</td>
              <td className="actions">
                <button className="link" onClick={() => issueToken(s)}>{s.enrolled ? 'Cài lại agent' : 'Lệnh cài agent'}</button>
                {s.status === 'Online' && <button className="link" onClick={() => runInfo(s)}>Kiểm tra</button>}
              </td>
            </tr>
          ))}
          {servers.length === 0 && <tr><td colSpan={8} className="muted">Chưa có máy chủ nào.</td></tr>}
        </tbody>
      </table>

      {job && (
        <div className="card">
          <p>Job <code>{job.type}</code>: <b>{job.status}</b> {job.error && <span className="error">{job.error}</span>}</p>
          {job.resultJson && <pre>{JSON.stringify(JSON.parse(job.resultJson), null, 2)}</pre>}
        </div>
      )}
    </section>
  )
}
