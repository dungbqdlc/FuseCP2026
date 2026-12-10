import { useEffect, useState } from 'react'
import { api, post, type Role, type User } from './api'

export function UsersPage({ me }: { me: User }) {
  const [users, setUsers] = useState<User[]>([])
  const [form, setForm] = useState({ username: '', password: '', email: '', role: 'Customer' as Role })
  const [error, setError] = useState<string>()

  const load = () => api<User[]>('/api/users').then(setUsers).catch(e => setError(e.message))
  useEffect(() => { load() }, [])

  async function add(e: React.FormEvent) {
    e.preventDefault()
    setError(undefined)
    try {
      await post('/api/users', { ...form, email: form.email || null })
      setForm({ ...form, username: '', password: '', email: '' })
      load()
    } catch (err) { setError((err as Error).message) }
  }

  const byId = new Map(users.map(u => [u.id, u.username]))
  return (
    <section>
      <h2>Người dùng</h2>
      <form className="inline" onSubmit={add}>
        <input placeholder="Tên đăng nhập" value={form.username} onChange={e => setForm({ ...form, username: e.target.value })} required />
        <input placeholder="Mật khẩu (≥ 10 ký tự)" type="password" value={form.password} onChange={e => setForm({ ...form, password: e.target.value })} required />
        <input placeholder="Email" value={form.email} onChange={e => setForm({ ...form, email: e.target.value })} />
        <select value={form.role} onChange={e => setForm({ ...form, role: e.target.value as Role })}>
          <option value="Customer">Khách hàng</option>
          <option value="Reseller">Reseller</option>
          {me.role === 'Admin' && <option value="Admin">Admin</option>}
        </select>
        <button type="submit">Tạo</button>
      </form>
      {error && <p className="error">{error}</p>}
      <table>
        <thead><tr><th>Tên đăng nhập</th><th>Vai trò</th><th>Thuộc</th><th>Email</th><th>Tạo lúc</th></tr></thead>
        <tbody>
          {users.map(u => (
            <tr key={u.id}>
              <td>{u.username}</td><td>{u.role}</td><td>{u.parentId ? byId.get(u.parentId) ?? '–' : '–'}</td>
              <td>{u.email ?? '–'}</td><td>{new Date(u.createdAt).toLocaleDateString()}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  )
}
