<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useApi } from '../api/inject'
import type { Destination } from '../api/destinations'
import { can } from '../session'

const api = useApi()
const destinations = ref<Destination[]>()
const error = ref<string>()

onMounted(async () => {
  try {
    destinations.value = await api.get<Destination[]>('/api/destinations')
  } catch (e) {
    error.value = (e as Error).message
  }
})
</script>

<template>
  <div class="page-title">
    <h1>Destinations</h1>
    <RouterLink v-if="can('admin')" to="/destinations/new" class="button primary">New destination</RouterLink>
  </div>
  <p v-if="error" class="error">{{ error }}</p>
  <p v-else-if="!destinations" class="muted">Loading…</p>
  <p v-else-if="destinations.length === 0" class="muted">No destinations yet.</p>
  <table v-else>
    <thead>
      <tr>
        <th>Name</th>
        <th>Type</th>
        <th>URL</th>
        <th>State</th>
      </tr>
    </thead>
    <tbody>
      <tr v-for="destination in destinations" :key="destination.id">
        <td>
          <RouterLink :to="`/destinations/${destination.id}`">{{ destination.name }}</RouterLink>
        </td>
        <td>{{ destination.type }}</td>
        <td>
          <code v-if="destination.url">{{ destination.url }}</code>
          <span v-if="!destination.secretsReadable" class="error">Secrets can't be decrypted</span>
        </td>
        <td>{{ destination.enabled ? 'Enabled' : 'Disabled' }}</td>
      </tr>
    </tbody>
  </table>
</template>
