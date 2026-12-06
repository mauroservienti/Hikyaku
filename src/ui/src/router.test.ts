import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import App from './App.vue'
import { routes } from './router'
import { setSession, type Role } from './session'

async function mountAt(path: string, roles: Role[] = ['admin']) {
  setSession(true, { subjectId: 'user-1', name: 'ada', roles })
  const router = createRouter({ history: createMemoryHistory(), routes })
  await router.push(path)
  const wrapper = mount(App, { global: { plugins: [router] } })
  await flushPromises()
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
