import { StrictMode, useEffect, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { api, auth, post, type User } from './api'
import { ServersPage } from './ServersPage'
import { UsersPage } from './UsersPage'
import { PlansPage } from './PlansPage'
import './style.css'

function Login({ onLogin }: { onLogin: () => void }) {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState<string>()
  async function submit(e: React.FormEvent) {
    e.preventDefault()
    setError(undefined)
    try {
      const res = await post<{ accessToken: string }>('/api/auth/login', { username, password })
      auth.set(res.accessToken)
      onLogin()
    } catch {
      setError('Sai tên đăng nhập hoặc mật khẩu.')
    }
  }
  return (
    <form className="login card" onSubmit={submit}>
      <h1>OpenHost Panel</h1>
      <label>Tên đăng nhập<input value={username} onChange={e => setUsername(e.target.value)} autoFocus /></label>
      <label>Mật khẩu<input type="password" value={password} onChange={e => setPassword(e.target.value)} /></label>
      {error && <p className="error">{error}</p>}
      <button type="submit">Đăng nhập</button>
    </form>
  )
}

type Page = 'servers' | 'users' | 'plans'

function App() {
  const [me, setMe] = useState<User | null>(null)
  const [loaded, setLoaded] = useState(false)
  const [page, setPage] = useState<Page>('servers')

  const loadMe = () => {
    if (!auth.token) { setLoaded(true); return }
    api<User>('/api/me').then(u => {
      setMe(u)
      setPage(u.role === 'Admin' ? 'servers' : 'users')
    }).catch(() => auth.set(null)).finally(() => setLoaded(true))
  }
  useEffect(loadMe, [])

  if (!loaded) return null
  if (!me) return <Login onLogin={loadMe} />

  const tabs: [Page, string, boolean][] = [
    ['servers', 'Máy chủ', me.role === 'Admin'],
    ['users', 'Người dùng', me.role !== 'Customer'],
    ['plans', 'Gói hosting', me.role !== 'Customer'],
  ]
  return (
    <div className="layout">
      <header>
        <strong>OpenHost</strong>
        <nav>
          {tabs.filter(t => t[2]).map(([key, label]) => (
            <button key={key} className={page === key ? 'active' : ''} onClick={() => setPage(key)}>{label}</button>
          ))}
        </nav>
        <span className="me">{me.username} ({me.role})</span>
        <button className="link" onClick={() => { auth.set(null); setMe(null) }}>Đăng xuất</button>
      </header>
      <main>
        {page === 'servers' && <ServersPage />}
        {page === 'users' && <UsersPage me={me} />}
        {page === 'plans' && <PlansPage />}
        {me.role === 'Customer' && <p>Trang dành cho khách hàng (website, database, DNS) sẽ có ở Giai đoạn 1.</p>}
      </main>
    </div>
  )
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>)
