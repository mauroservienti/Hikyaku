<script setup lang="ts">
import { onMounted } from 'vue'
import { RouterLink } from 'vue-router'
import { useApi } from '../api/inject'
import { query, usePagedLog, type AuditLogEntry } from '../api/logs'
import LogResults from '../components/LogResults.vue'
import LogTimestamp from '../components/LogTimestamp.vue'
import TimeRangeField from '../components/TimeRangeField.vue'
import { useRouteQuery } from '../routeQuery'
import { resolveRange } from '../time'

const api = useApi()
// Changes are rare, so the audit log shows all of them unless a range is picked
const filters = useRouteQuery({ entityId: '', range: 'all', from: '', to: '' })

const log = usePagedLog<AuditLogEntry>(api, (before) => {
  const { entityId, range, from, to } = filters.values.value
  return '/api/audit-log' + query({ entityId: entityId.trim(), ...resolveRange(range, new Date(), { from, to }), before })
})

filters.onChange(() => log.reload())

/** Where the changed entity is shown, if it has a page. */
function link(entry: AuditLogEntry): string | undefined {
  if (entry.action === 'Deleted') {
    return undefined
  }
  return { Destination: `/destinations/${entry.entityId}`, Rule: `/rules/${entry.entityId}` }[entry.entityType]
}

onMounted(() => log.reload())
</script>

<template>
  <h1>Audit log</h1>
  <p class="muted">Every change to destinations and rules, and every acknowledged error-queue entry. Secret values are never recorded.</p>
  <form class="toolbar" @submit.prevent>
    <label>
      Destination or rule ID
      <input :value="filters.values.value.entityId" size="38" @change="filters.set({ entityId: ($event.target as HTMLInputElement).value.trim() })" />
    </label>
    <TimeRangeField v-bind="filters.values.value" @change="filters.set($event)" />
  </form>
  <LogResults :count="log.entries.value.length" :more="log.next.value !== null" :loading="log.loading.value" :refresh="log.refresh" />

  <p v-if="log.error.value" class="error">{{ log.error.value }}</p>
  <p v-else-if="!log.loading.value && log.entries.value.length === 0" class="muted">No changes recorded.</p>
  <table v-if="log.entries.value.length > 0">
    <thead>
      <tr>
        <th>Time</th>
        <th>User</th>
        <th>Change</th>
        <th>Fields</th>
      </tr>
    </thead>
    <tbody>
      <tr v-for="entry in log.entries.value" :key="entry.id" :class="{ fresh: log.fresh.value.has(entry.id) }">
        <td><LogTimestamp :value="entry.occurredAt" /></td>
        <td :title="entry.subjectId">{{ entry.subjectName }}</td>
        <td>
          {{ entry.action }} {{ entry.entityType }}
          <RouterLink v-if="link(entry)" :to="link(entry)!"><code>{{ entry.entityId }}</code></RouterLink>
          <code v-else>{{ entry.entityId }}</code>
        </td>
        <td>{{ entry.changedFields.join(', ') }}</td>
      </tr>
    </tbody>
  </table>
  <p v-if="log.next.value !== null">
    <button type="button" :disabled="log.loading.value" @click="log.loadMore()">Load more</button>
  </p>
</template>
