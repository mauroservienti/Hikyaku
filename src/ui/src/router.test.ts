import App from './App.vue'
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
