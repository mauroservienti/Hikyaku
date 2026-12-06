import { flushPromises, mount } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import App from './App.vue'
import { routes } from './router'

async function mountAt(path: string) {
  const router = createRouter({ history: createMemoryHistory(), routes })
  await router.push(path)
  const wrapper = mount(App, { global: { plugins: [router] } })
  await flushPromises()
  return wrapper
}

describe('routes', () => {
  it('lands on the health page', async () => {
    const wrapper = await mountAt('/')
    expect(wrapper.find('h1').text()).toBe('Health')
  })

  it('shows a not-found page for an unknown path', async () => {
    const wrapper = await mountAt('/no/such/page')
    expect(wrapper.find('h1').text()).toBe('Page not found')
  })
})
