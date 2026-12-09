<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useApi } from '../api/inject'
import type { Destination } from '../api/destinations'
import { deliveryOutcomes, query, usePagedLog, type Delivery } from '../api/logs'
import { eventTypes } from '../api/rules'
import LogResults from '../components/LogResults.vue'
import LogTimestamp from '../components/LogTimestamp.vue'
import TimeRangeField from '../components/TimeRangeField.vue'
import { useRouteQuery } from '../routeQuery'
import { defaultTimeRange, formatTime, resolveRange } from '../time'

const api = useApi()
const destinations = ref<Destination[]>([])
const names = computed(() => new Map(destinations.value.map((d) => [d.id, d.name])))

const filters = useRouteQuery({ destination: '', outcome: '', eventType: '', range: defaultTimeRange, from: '', to: '' })

const log = usePagedLog<Delivery>(api, (before) => {
  const { destination, outcome, eventType, range, from, to } = filters.values.value
  return '/api/deliveries' + query({ destination, outcome, eventType, ...resolveRange(range, new Date(), { from, to }), before })
})

filters.onChange(() => log.reload())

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
  <form class="toolbar" @submit.prevent>
    <label>
      Destination
      <select :value="filters.values.value.destination" @change="filters.set({ destination: ($event.target as HTMLSelectElement).value })">
        <option value="">All</option>
        <option v-for="destination in destinations" :key="destination.id" :value="destination.id">{{ destination.name }}</option>
      </select>
    </label>
    <label>
      Outcome
      <select :value="filters.values.value.outcome" @change="filters.set({ outcome: ($event.target as HTMLSelectElement).value })">
        <option value="">All</option>
        <option v-for="outcome in deliveryOutcomes" :key="outcome" :value="outcome">{{ outcome }}</option>
      </select>
    </label>
    <label>
      Event
      <select :value="filters.values.value.eventType" @change="filters.set({ eventType: ($event.target as HTMLSelectElement).value })">
        <option value="">All</option>
        <option v-for="type in eventTypes" :key="type" :value="type">{{ type }}</option>
      </select>
    </label>
    <TimeRangeField v-bind="filters.values.value" @change="filters.set($event)" />
  </form>
  <LogResults :count="log.entries.value.length" :more="log.next.value !== null" :loading="log.loading.value" :refresh="log.refresh" />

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
      <tr v-for="delivery in log.entries.value" :key="delivery.id" :class="{ fresh: log.fresh.value.has(delivery.id) }">
        <td><LogTimestamp :value="delivery.recordedAt" /></td>
        <td>
          <RouterLink :to="`/destinations/${delivery.destinationId}`">{{ names.get(delivery.destinationId) ?? delivery.destinationId }}</RouterLink>
        </td>
        <td>{{ delivery.eventType }}</td>
        <td :class="`outcome-${delivery.outcome}`">
          {{ delivery.outcome }}<span v-if="delivery.errorCategory" class="muted"> ({{ delivery.errorCategory }})</span>
          <span v-if="delivery.scheduledFor" class="muted"> until {{ formatTime(delivery.scheduledFor) }}</span>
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
