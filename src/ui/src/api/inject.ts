import { inject, type InjectionKey } from 'vue'
import type { Api } from './http'

export const apiKey: InjectionKey<Api> = Symbol('api')

export function useApi(): Api {
  const api = inject(apiKey)
  if (!api) {
    throw new Error('The API client is missing: provide it with apiKey.')
  }
  return api
}
