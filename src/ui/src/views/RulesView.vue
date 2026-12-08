<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { useApi } from '../api/inject'
import type { Destination } from '../api/destinations'
import { describeFilter, type Rule } from '../api/rules'
import { can } from '../session'

const api = useApi()
const route = useRoute()
const router = useRouter()

const destinations = ref<Destination[]>([])
const rules = ref<Rule[]>()
const error = ref<string>()

const destinationFilter = computed({
  get: () => (typeof route.query.destination === 'string' ? route.query.destination : ''),
  set: (value: string) => router.replace({ query: value ? { destination: value } : {} }),
})

const names = computed(() => new Map(destinations.value.map((d) => [d.id, d.name])))

async function load() {
  error.value = undefined
  try {
    const query = destinationFilter.value ? `?destination=${encodeURIComponent(destinationFilter.value)}` : ''
    rules.value = await api.get<Rule[]>(`/api/rules${query}`)
  } catch (e) {
    error.value = (e as Error).message
  }
}

onMounted(async () => {
  try {
    destinations.value = await api.get<Destination[]>('/api/destinations')
  } catch (e) {
    error.value = (e as Error).message
  }
  await load()
})

watch(destinationFilter, load)
</script>

<template>
  <div class="page-title">
    <h1>Rules</h1>
    <RouterLink
      v-if="can('admin') && destinations.length > 0"
      :to="{ path: '/rules/new', query: destinationFilter ? { destination: destinationFilter } : {} }"
      class="button primary"
      >New rule</RouterLink
    >
  </div>
  <p class="muted">An event goes to a destination when at least one of its enabled rules matches, and only once.</p>

  <div class="toolbar">
    <label>
      Destination
      <select v-model="destinationFilter">
        <option value="">All</option>
        <option v-for="destination in destinations" :key="destination.id" :value="destination.id">{{ destination.name }}</option>
      </select>
    </label>
  </div>

  <p v-if="error" class="error">{{ error }}</p>
  <p v-else-if="!rules" class="muted">Loading…</p>
  <p v-else-if="rules.length === 0" class="muted">No rules yet.</p>
  <table v-else>
    <thead>
      <tr>
        <th>Destination</th>
        <th>Events</th>
        <th>Filter</th>
        <th>State</th>
        <th></th>
      </tr>
    </thead>
    <tbody>
      <tr v-for="rule in rules" :key="rule.id">
        <td>{{ names.get(rule.destinationId) ?? rule.destinationId }}</td>
        <td>{{ rule.eventTypes.join(', ') }}</td>
        <td>{{ describeFilter(rule) }}</td>
        <td>{{ rule.enabled ? 'Enabled' : 'Disabled' }}</td>
        <td><RouterLink :to="`/rules/${rule.id}`">{{ can('writer') ? 'Edit' : 'View' }}</RouterLink></td>
      </tr>
    </tbody>
  </table>
</template>
