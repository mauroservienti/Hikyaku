<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useApi } from '../api/inject'
import type { Destination } from '../api/destinations'
import { deliveryOutcomes, formatTime, query, usePagedLog, type Delivery } from '../api/logs'
import { eventTypes } from '../api/rules'

const api = useApi()
const destinations = ref<Destination[]>([])
const names = computed(() => new Map(destinations.value.map((d) => [d.id, d.name])))

const filters = reactive({ destination: '', outcome: '', eventType: '', from: '', to: '' })

/** Datetime inputs are local time; the API takes ISO 8601. */
function iso(local: string): string {
  return local ? new Date(local).toISOString() : ''
}

const log = usePagedLog<Delivery>(api, (before) =>
  '/api/deliveries' +
  query({
    destination: filters.destination,
    outcome: filters.outcome,
    eventType: filters.eventType,
    from: iso(filters.from),
    to: iso(filters.to),
    before,
  }),
)

onMounted(async () => {
  try {
    destinations.value = await api.get<Destination[]>('/api/destinations')
  } catch {
    // The log still shows destination IDs
  }
  await log.reload()
})
</script>

<template>
  <h1>Deliveries</h1>
  <form class="toolbar" @submit.prevent="log.reload()">
    <label>
      Destination
      <select v-model="filters.destination">
        <option value="">All</option>
        <option v-for="destination in destinations" :key="destination.id" :value="destination.id">{{ destination.name }}</option>
      </select>
    </label>
    <label>
      Outcome
      <select v-model="filters.outcome">
        <option value="">All</option>
        <option v-for="outcome in deliveryOutcomes" :key="outcome" :value="outcome">{{ outcome }}</option>
      </select>
    </label>
    <label>
      Event
      <select v-model="filters.eventType">
        <option value="">All</option>
        <option v-for="type in eventTypes" :key="type" :value="type">{{ type }}</option>
      </select>
    </label>
    <label>From <input v-model="filters.from" type="datetime-local" /></label>
    <label>To <input v-model="filters.to" type="datetime-local" /></label>
    <button type="submit">Apply</button>
  </form>

  <p v-if="log.error.value" class="error">{{ log.error.value }}</p>
  <p v-else-if="!log.loading.value && log.entries.value.length === 0" class="muted">No deliveries match.</p>
  <table v-if="log.entries.value.length > 0">
    <thead>
      <tr>
        <th>Time</th>
        <th>Destination</th>
        <th>Event</th>
        <th>Outcome</th>
        <th>HTTP</th>
        <th>Duration</th>
        <th>Attempt</th>
      </tr>
    </thead>
    <tbody>
      <tr v-for="delivery in log.entries.value" :key="delivery.id">
        <td>{{ formatTime(delivery.recordedAt) }}</td>
        <td>
          <RouterLink :to="`/destinations/${delivery.destinationId}`">{{ names.get(delivery.destinationId) ?? delivery.destinationId }}</RouterLink>
        </td>
        <td>{{ delivery.eventType }}</td>
        <td :class="`outcome-${delivery.outcome}`">
          {{ delivery.outcome }}<span v-if="delivery.errorCategory" class="muted"> ({{ delivery.errorCategory }})</span>
        </td>
        <td>{{ delivery.httpStatus ?? '' }}</td>
        <td>{{ delivery.durationMs === null ? '' : `${delivery.durationMs} ms` }}</td>
        <td>{{ delivery.attempt }}</td>
      </tr>
    </tbody>
  </table>
  <p v-if="log.next.value !== null">
    <button type="button" :disabled="log.loading.value" @click="log.loadMore()">Load more</button>
  </p>
</template>
