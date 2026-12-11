import { createApp } from 'vue'
import App from './App.vue'
import StartupError from './StartupError.vue'
import { Auth, callbackPaths, type AuthConfiguration } from './auth'
import { createApi } from './api/http'
import { apiKey } from './api/inject'
import { createAppRouter } from './router'
import { setSession, type CurrentUser } from './session'
import './styles.css'

async function start() {
  const response = await fetch('/api/auth/configuration', { credentials: 'omit' })
  if (!response.ok) {
    throw new Error(`Hikyaku's sign-in settings couldn't be read (status ${response.status}).`)
  }
  const configuration = (await response.json()) as AuthConfiguration
  const auth = configuration.enabled ? new Auth(configuration, window.location.origin) : undefined

  if (auth) {
    // The hidden frame that renews tokens loads this page: it only completes the renewal
    if (window.location.pathname === callbackPaths.silentRenew) {
      await auth.manager.signinSilentCallback()
      return
    }

    if (window.location.pathname === callbackPaths.signIn) {
      const user = await auth.manager.signinRedirectCallback()
      const returnTo = typeof user.state === 'string' && user.state.startsWith('/') ? user.state : '/'
      window.history.replaceState(null, '', returnTo)
    }

    if (!(await auth.token())) {
      await auth.signIn(window.location.pathname + window.location.search)
      return
    }
  }

  const api = createApi({
    token: () => auth?.token() ?? Promise.resolve(undefined),
    onUnauthorized: () => void auth?.signIn(window.location.pathname + window.location.search),
  })
  const user = await api.get<CurrentUser>('/api/me')
  setSession(configuration.enabled, user)

  const app = createApp(App)
  app.provide(apiKey, api)
  app.provide('signOut', () => auth?.signOut())
  app.use(createAppRouter()).mount('#app')
}

start().catch((error: unknown) => {
  createApp(StartupError, { message: error instanceof Error ? error.message : String(error) }).mount('#app')
})
