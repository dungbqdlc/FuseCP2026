import { StrictMode, useEffect, useState } from 'react'
import { createRoot } from 'react-dom/client'
import { App as AntApp, ConfigProvider, Spin, theme } from 'antd'
import viVN from 'antd/locale/vi_VN'
import { api, auth, type User } from './api'
import { LoginPage } from './pages/Login'
import { Shell } from './Shell'
import './global.css'

function Root() {
  const [me, setMe] = useState<User | null>(null)
  const [loaded, setLoaded] = useState(false)

  const loadMe = () => {
    if (!auth.token) { setLoaded(true); return }
    api<User>('/api/me').then(setMe).catch(() => auth.set(null)).finally(() => setLoaded(true))
  }
  useEffect(loadMe, [])

  if (!loaded) return <div className="center"><Spin size="large" /></div>
  if (!me) return <LoginPage onLogin={loadMe} />
  return <Shell me={me} onLogout={() => { auth.set(null); setMe(null) }} />
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <ConfigProvider
      locale={viVN}
      theme={{
        algorithm: theme.defaultAlgorithm,
        token: { colorPrimary: '#2563eb', borderRadius: 8, fontFamily: "Inter, system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif" },
        components: { Layout: { siderBg: '#0f172a', headerBg: '#ffffff' }, Menu: { darkItemBg: '#0f172a', darkSubMenuItemBg: '#0f172a' } },
      }}
    >
      <AntApp><Root /></AntApp>
    </ConfigProvider>
  </StrictMode>,
)
