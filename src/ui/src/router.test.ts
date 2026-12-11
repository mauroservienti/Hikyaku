import App from './App.vue'
import { createAppRouter } from './router'
import type { Role } from './session'
import { fakeApi, mountPage } from './testing/fakes'
import { healthyReport, webhook } from './testing/fixtures'

async function mountAt(path: string, roles: Role[] = ['admin']) {
  const { api } = fakeApi({
    '/api/health-report': healthyReport,
    '/api/rules': [],
    '/api/destinations': [webhook],
    '/api/error-queue': { entries: [], next: null },
  })
  const { wrapper } = await mountPage(App, path, api, roles)
  return wrapper
}

describe('app shell', () => {
  it('lands on the health page', async () => {
    const wrapper = await mountAt('/')
    expect(wrapper.find('h1').text()).toBe('Health')
  })

  it('shows a not-found page for an unknown path', async () => {
    const wrapper = await mountAt('/no/such/page')
    expect(wrapper.find('h1').text()).toBe('Page not found')
  })

  it('shows who is signed in', async () => {
    const wrapper = await mountAt('/')
    expect(wrapper.find('.app-user').text()).toContain('ada')
  })

  it('explains a missing role instead of showing pages', async () => {
    const wrapper = await mountAt('/', [])
    expect(wrapper.find('.error').text()).toContain("don't have a Hikyaku role")
    expect(wrapper.find('h1').exists()).toBe(false)
  })
})

describe('browser router', () => {
  afterEach(() => window.history.replaceState(null, '', '/'))

  it('starts at the page the sign-in callback returns to', async () => {
    // What main.ts does after the identity provider redirects back
    window.history.replaceState(null, '', '/signin-callback?code=c&state=s')
    window.history.replaceState(null, '', '/deliveries?range=all')

    const router = createAppRouter()
    await router.push(router.options.history.location)

    expect(router.currentRoute.value.fullPath).toBe('/deliveries?range=all')
    expect(window.location.pathname).toBe('/deliveries')
  })
})
