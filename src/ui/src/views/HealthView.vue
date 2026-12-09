<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { useApi } from '../api/inject'
import type { Destination } from '../api/destinations'
import { describeCounts, setupChecklist, type ErrorQueueEntry, type HealthReport } from '../api/health'
import { formatTime, usePagedLog } from '../api/logs'
import type { Rule } from '../api/rules'
import { can } from '../session'

/** The report is refreshed in the background every 30 seconds (docs/design.md section 7.1). */
const refreshEvery = 30_000

const api = useApi()
const report = ref<HealthReport>()
const rules = ref<Rule[]>([])
const destinations = ref<Destination[]>([])
const error = ref<string>()
const acknowledgeError = ref<string>()

const errorQueue = usePagedLog<ErrorQueueEntry>(api, (before) => `/api/error-queue${before === null ? '' : `?before=${before}`}`)
const names = computed(() => new Map(destinations.value.map((d) => [d.id, d.name])))
const checklist = computed(() => (report.value ? setupChecklist(report.value, destinations.value.length, rules.value.filter((rule) => rule.enabled).length) : []))
const setupDone = computed(() => checklist.value.every((item) => item.done))

const checks = computed(() => {
  const r = report.value
  if (!r) {
    return []
  }
  return [
    { name: 'Transport', check: r.transport, detail: r.transport.lastMessageReceivedAt ? `Last message received ${formatTime(r.transport.lastMessageReceivedAt)}` : 'No message received since startup' },
    { name: 'Database', check: r.database, detail: r.database.reachable ? `Reachable, ${r.database.roundTripMs} ms` : 'Not reachable' },
    {
      name: 'ServiceControl',
      check: r.serviceControl,
      detail: r.serviceControl.lastEventAt ? `Last event ${formatTime(r.serviceControl.lastEventAt)}` : 'No event since startup',
      // No event for a while is a notice, not a problem: a system where nothing fails sends none
      notice: r.serviceControl.status === 'Healthy' && r.serviceControl.quietSince ? 'Quiet' : undefined,
    },
    { name: 'Deliveries', check: r.deliveries, detail: `${r.deliveries.destinations.length} destinations` },
    { name: 'Error queue', check: r.errorQueue, detail: `${r.errorQueue.unacknowledged} unacknowledged` },
    { name: 'Secrets', check: r.secrets, detail: r.secrets.activeKeyExpiresAt ? `Active key expires ${formatTime(r.secrets.activeKeyExpiresAt)}` : 'Key ring readable' },
  ]
})

async function refresh() {
  try {
    const [nextReport, nextRules, nextDestinations] = await Promise.all([
      api.get<HealthReport>('/api/health-report'),
      api.get<Rule[]>('/api/rules'),
      api.get<Destination[]>('/api/destinations'),
    ])
    report.value = nextReport
    rules.value = nextRules
    destinations.value = nextDestinations
    error.value = undefined
  } catch (e) {
    error.value = (e as Error).message
  }
}

async function acknowledge(entry: ErrorQueueEntry) {
  acknowledgeError.value = undefined
  try {
    await api.send('POST', `/api/error-queue/${entry.id}/acknowledge`)
    errorQueue.entries.value = errorQueue.entries.value.filter((e) => e.id !== entry.id)
    await refresh()
  } catch (e) {
    acknowledgeError.value = (e as Error).message
  }
}

let timer: ReturnType<typeof setInterval> | undefined
onMounted(async () => {
  await Promise.all([refresh(), errorQueue.reload()])
  timer = setInterval(refresh, refreshEvery)
})
onUnmounted(() => clearInterval(timer))
</script>

<template>
  <h1>Health</h1>
  <p v-if="error" class="error">{{ error }}</p>
  <p v-else-if="!report" class="muted">Loading…</p>
  <template v-else>
    <p class="overall">
      <strong :class="`status-${report.status}`">{{ report.status }}</strong>
      <span class="muted">
        · checked {{ formatTime(report.checkedAt) }} · {{ report.instance.endpointName }} {{ report.instance.version }} on
        {{ report.instance.transportType }} and {{ report.instance.storageType }}, running since {{ formatTime(report.instance.startedAt) }}
      </span>
    </p>

    <section v-if="!setupDone" class="checklist">
      <h2>Setup</h2>
      <ul>
        <li v-for="item in checklist" :key="item.label" :class="{ done: item.done }">
          <span aria-hidden="true">{{ item.done ? '✓' : '○' }}</span>
          <span>
            {{ item.label }}<span class="visually-hidden">{{ item.done ? ': done' : ': to do' }}</span>
            <span v-if="!item.done" class="hint muted"><br />{{ item.hint }}</span>
          </span>
        </li>
      </ul>
    </section>

    <div class="checks">
      <div v-for="item in checks" :key="item.name" class="check" :class="`check-${item.notice ?? item.check.status}`">
        <h3>{{ item.name }} <span :class="`status-${item.notice ?? item.check.status}`">{{ item.notice ?? item.check.status }}</span></h3>
        <p class="muted">{{ item.detail }}</p>
        <p v-if="item.check.description">{{ item.check.description }}</p>
      </div>
    </div>

    <section v-if="report.database.pendingScripts.length > 0">
      <h2>Pending schema scripts</h2>
      <p><code v-for="script in report.database.pendingScripts" :key="script">{{ script }} </code></p>
    </section>

    <section v-if="report.deliveries.destinations.length > 0">
      <h2>Deliveries by destination</h2>
      <table>
        <thead>
          <tr>
            <th>Destination</th>
            <th>Last success</th>
            <th>Last failure</th>
            <th>Failures in a row</th>
            <th>Last hour</th>
            <th>Last 24 hours</th>
            <th>Throttled, waiting</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="destination in report.deliveries.destinations" :key="destination.destinationId">
            <td>
              <RouterLink :to="`/destinations/${destination.destinationId}`">{{ destination.name }}</RouterLink>
              <span v-if="!destination.enabled" class="muted"> (disabled)</span>
            </td>
            <td>{{ formatTime(destination.lastSuccessAt) }}</td>
            <td>{{ formatTime(destination.lastFailureAt) }}</td>
            <td :class="{ 'status-Degraded': destination.consecutiveFailures >= report.deliveries.consecutiveFailuresWarning }">
              {{ destination.consecutiveFailures }}
            </td>
            <td>{{ describeCounts(destination.lastHour) }}</td>
            <td>{{ describeCounts(destination.last24Hours) }}</td>
            <td>{{ destination.waiting === 0 ? '' : `${destination.waiting} until ${formatTime(destination.waitingUntil)}` }}</td>
          </tr>
        </tbody>
      </table>
    </section>

    <section v-if="Object.keys(report.serviceControl.lastEvents).length > 0">
      <h2>Events from ServiceControl</h2>
      <table>
        <thead>
          <tr>
            <th>Event</th>
            <th>Last received</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="(at, type) in report.serviceControl.lastEvents" :key="type">
            <td>{{ type }}</td>
            <td>{{ formatTime(at) }}</td>
          </tr>
        </tbody>
      </table>
    </section>
  </template>

  <section id="error-queue">
    <h2>Error queue</h2>
    <p class="muted">
      Messages Hikyaku moved to its error queue. Acknowledging an entry hides it here; the message stays in the queue.
    </p>
    <p v-if="errorQueue.error.value" class="error">{{ errorQueue.error.value }}</p>
    <p v-if="acknowledgeError" class="error">{{ acknowledgeError }}</p>
    <p v-if="!errorQueue.loading.value && errorQueue.entries.value.length === 0 && !errorQueue.error.value" class="muted">
      Nothing to deal with.
    </p>
    <table v-if="errorQueue.entries.value.length > 0">
      <thead>
        <tr>
          <th>Moved</th>
          <th>What</th>
          <th>Error</th>
          <th v-if="can('writer')"></th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="entry in errorQueue.entries.value" :key="entry.id">
          <td>{{ formatTime(entry.movedAt) }}</td>
          <td>
            <template v-if="entry.kind === 'Delivery'">
              {{ entry.eventType }} to
              <RouterLink v-if="entry.destinationId" :to="`/destinations/${entry.destinationId}`">{{
                names.get(entry.destinationId) ?? entry.destinationId
              }}</RouterLink>
            </template>
            <template v-else>{{ entry.eventType ?? entry.messageType }} for {{ entry.subject }}</template>
            <br /><span class="muted">Message {{ entry.messageId }}</span>
          </td>
          <td>
            <code v-if="entry.exceptionType">{{ entry.exceptionType }}</code>
            <br v-if="entry.exceptionType && entry.exceptionMessage" />{{ entry.exceptionMessage }}
          </td>
          <td v-if="can('writer')"><button type="button" @click="acknowledge(entry)">Acknowledge</button></td>
        </tr>
      </tbody>
    </table>
    <p v-if="errorQueue.next.value !== null">
      <button type="button" :disabled="errorQueue.loading.value" @click="errorQueue.loadMore()">Load more</button>
    </p>
  </section>
</template>
