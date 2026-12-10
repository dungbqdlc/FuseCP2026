export type Role = 'Admin' | 'Reseller' | 'Customer'
export interface User { id: string; username: string; email?: string; role: Role; parentId?: string; isActive: boolean; createdAt: string }
export interface Server {
  id: string; name: string; hostname?: string; os?: string; osDescription?: string; agentVersion?: string
  status: 'Pending' | 'Online' | 'Offline' | 'Disabled'; lastSeenAt?: string; capabilities: string[]
  cpuPercent?: number; memoryTotalBytes?: number; memoryUsedBytes?: number; diskTotalBytes?: number; diskFreeBytes?: number; enrolled: boolean
}
export interface EnrollmentToken { token: string; expiresAt: string; linuxInstallCommand: string; windowsInstallCommand: string }
export interface Job { id: string; serverId: string; type: string; status: 'Pending' | 'Running' | 'Succeeded' | 'Failed'; attempts: number; resultJson?: string; error?: string; createdAt: string; startedAt?: string; finishedAt?: string }
export interface Package { id: string; name: string; customerId: string; planId: string; serverId?: string; status: 'Active' | 'Suspended' | 'Cancelled'; createdAt: string }
export interface QuotaUsage { key: string; limit: number; used: number }
export interface Plan { id: string; name: string; ownerId: string; serverId?: string; quotas: { key: string; limit: number }[] }

const TOKEN_KEY = 'openhost.token'
export const auth = {
  get token() { return sessionStorage.getItem(TOKEN_KEY) },
  set(token: string | null) { token ? sessionStorage.setItem(TOKEN_KEY, token) : sessionStorage.removeItem(TOKEN_KEY) },
}

export class ApiError extends Error {
  constructor(public status: number, message: string) { super(message) }
}

export async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers)
  if (init.body) headers.set('Content-Type', 'application/json')
  if (auth.token) headers.set('Authorization', `Bearer ${auth.token}`)
  const res = await fetch(path, { ...init, headers })
  if (res.status === 401 && auth.token) { auth.set(null); location.reload() }
  if (!res.ok) {
    let msg = `HTTP ${res.status}`
    try {
      const body = await res.json()
      msg = body.errors ? Object.values(body.errors).flat().join(' ') : body.title ?? msg
    } catch { /* not JSON */ }
    throw new ApiError(res.status, msg)
  }
  return res.status === 204 ? (undefined as T) : res.json()
}

export const post = <T,>(path: string, body?: unknown) =>
  api<T>(path, { method: 'POST', body: body === undefined ? undefined : JSON.stringify(body) })

export function bytes(n?: number) {
  if (!n) return '–'
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let i = 0
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++ }
  return `${n.toFixed(1)} ${units[i]}`
}
