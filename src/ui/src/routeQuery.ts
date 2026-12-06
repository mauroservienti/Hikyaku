import { computed, watch } from 'vue'
import { useRoute, useRouter, type LocationQuery } from 'vue-router'

/**
 * A page's filters, kept in its URL so that a link reproduces the same view. Each filter has a default, which is left
 * out of the URL.
 */
export function useRouteQuery<const K extends string>(defaults: Record<K, string>) {
  const route = useRoute()
  const router = useRouter()
  const name = route.name

  const values = computed(() => {
    const result = { ...defaults }
    for (const key of Object.keys(defaults) as K[]) {
      const value = route.query[key]
      if (typeof value === 'string') {
        result[key] = value
      }
    }
    return result
  })

  /** Changes several filters at once, replacing the history entry. */
  function set(changes: Partial<Record<K, string>>) {
    const query: LocationQuery = { ...route.query }
    for (const [key, value] of Object.entries(changes) as [K, string | undefined][]) {
      if (value === undefined || value === '' || value === defaults[key]) {
        delete query[key]
      } else {
        query[key] = value
      }
    }
    return router.replace({ query })
  }

  /** Calls <paramref name="changed"/> when the filters change while the page is shown. */
  function onChange(changed: () => void) {
    watch(
      () => JSON.stringify(values.value),
      () => {
        if (route.name === name) {
          changed()
        }
      },
    )
  }

  return { values, set, onChange }
}
