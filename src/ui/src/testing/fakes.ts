import { flushPromises, mount } from '@vue/test-utils'
import type { Component } from 'vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { Api } from '../api/http'
import { apiKey } from '../api/inject'
import { routes } from '../router'
import { setSession, type Role } from '../session'

/** An API that answers GETs from <paramref name="responses"/> by path and records what was sent. */
export function fakeApi(responses: Record<string, unknown> = {}, sent: Record<string, unknown> = {}) {
  const calls: { method: string; path: string; body?: unknown }[] = []
  const api: Api = {
    get: async <T>(path: string) => {
      calls.push({ method: 'GET', path })
      if (!(path in responses)) {
        throw new Error(`No fake response for GET ${path}`)
      }
      return responses[path] as T
    },
    send: async <T>(method: string, path: string, body?: unknown) => {
      calls.push({ method, path, body })
      return sent[`${method} ${path}`] as T
    },
  }
  return { api, calls }
}

/** Mounts a page at <paramref name="path"/> for a user with <paramref name="roles"/>. */
export async function mountPage(component: Component, path: string, api: Api, roles: Role[], props: Record<string, unknown> = {}) {
  setSession(true, { subjectId: 'user-1', name: 'ada', roles })
  const router = createRouter({ history: createMemoryHistory(), routes })
  await router.push(path)
  const wrapper = mount(component, { props, global: { plugins: [router], provide: { [apiKey as symbol]: api } } })
  await flushPromises()
  return { wrapper, router }
}
