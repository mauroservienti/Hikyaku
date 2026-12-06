<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { RouterLink, useRoute } from 'vue-router'
import { useApi } from '../api/inject'
import { formatTime, query, usePagedLog, type AuditLogEntry } from '../api/logs'

const api = useApi()
const route = useRoute()
const entityId = ref(typeof route.query.entityId === 'string' ? route.query.entityId : '')

const log = usePagedLog<AuditLogEntry>(api, (before) => '/api/audit-log' + query({ entityId: entityId.value.trim(), before }))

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
  <form class="toolbar" @submit.prevent="log.reload()">
    <label>Destination or rule ID <input v-model="entityId" size="38" /></label>
    <button type="submit">Apply</button>
  </form>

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
      <tr v-for="entry in log.entries.value" :key="entry.id">
        <td>{{ formatTime(entry.occurredAt) }}</td>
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
