<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import FieldError from '../components/FieldError.vue'
import { ApiError } from '../api/http'
import { useApi } from '../api/inject'
import type { Destination } from '../api/destinations'
import { emptyRuleForm, eventTypes, severities, toRuleForm, toRuleRequest, type Rule, type RuleForm } from '../api/rules'
import { can } from '../session'

/** The rule to edit, or undefined to create one. */
const props = defineProps<{ id?: string }>()

const api = useApi()
const route = useRoute()
const router = useRouter()

const creating = computed(() => props.id === undefined)
const editable = computed(() => (creating.value ? can('admin') : can('writer')))

const destinations = ref<Destination[]>([])
const rule = ref<Rule>()
const form = ref<RuleForm>(emptyRuleForm(typeof route.query.destination === 'string' ? route.query.destination : ''))
const loadError = ref<string>()
const saveError = ref<string>()
const fieldErrors = ref<Record<string, string[]>>({})
const saving = ref(false)
const saved = ref(false)
const confirmingDelete = ref(false)

onMounted(async () => {
  try {
    destinations.value = await api.get<Destination[]>('/api/destinations')
    if (props.id !== undefined) {
      rule.value = await api.get<Rule>(`/api/rules/${props.id}`)
      form.value = toRuleForm(rule.value)
    }
  } catch (e) {
    loadError.value = e instanceof ApiError && e.status === 404 ? 'This rule doesn’t exist.' : (e as Error).message
  }
})

const listLink = computed(() => ({ path: '/rules', query: form.value.destinationId ? { destination: form.value.destinationId } : {} }))

async function save() {
  saving.value = true
  saved.value = false
  saveError.value = undefined
  fieldErrors.value = {}
  try {
    const request = toRuleRequest(form.value)
    if (props.id === undefined) {
      const created = await api.send<Rule>('POST', '/api/rules', request)
      await router.push(`/rules/${created.id}`)
      return
    }
    rule.value = await api.send<Rule>('PUT', `/api/rules/${props.id}`, request)
    form.value = toRuleForm(rule.value)
    saved.value = true
  } catch (e) {
    saveError.value = (e as Error).message
    fieldErrors.value = e instanceof ApiError ? e.errors : {}
  } finally {
    saving.value = false
  }
}

async function remove() {
  try {
    await api.send('DELETE', `/api/rules/${props.id}`)
    await router.push(listLink.value)
  } catch (e) {
    saveError.value = (e as Error).message
    confirmingDelete.value = false
  }
}
</script>

<template>
  <p><RouterLink :to="listLink">← Rules</RouterLink></p>
  <h1>{{ creating ? 'New rule' : 'Rule' }}</h1>

  <p v-if="loadError" class="error">{{ loadError }}</p>
  <template v-else-if="creating || rule">
    <form class="form" @submit.prevent="save">
      <fieldset :disabled="!editable || saving">
        <label for="destination">Destination</label>
        <select id="destination" v-model="form.destinationId" required>
          <option value="" disabled>Choose a destination</option>
          <option v-for="destination in destinations" :key="destination.id" :value="destination.id">{{ destination.name }}</option>
        </select>
        <FieldError :errors="fieldErrors" field="destinationId" />

        <label>Events</label>
        <div class="checkbox-grid">
          <label v-for="type in eventTypes" :key="type" class="checkbox">
            <input v-model="form.eventTypes" type="checkbox" :value="type" /> {{ type }}
          </label>
        </div>
        <FieldError :errors="fieldErrors" field="eventTypes" />

        <label for="endpoint-pattern">Endpoint</label>
        <input id="endpoint-pattern" v-model="form.endpointPattern" maxlength="200" placeholder="Any endpoint" />
        <p class="hint muted">An exact endpoint name, or a pattern such as Sales.*. ServiceControlUnreachable and ServiceControlRestored have no endpoint, so a rule with one never matches them.</p>
        <FieldError :errors="fieldErrors" field="endpointPattern" />

        <label for="minimum-severity">Minimum severity</label>
        <select id="minimum-severity" v-model="form.minimumSeverity">
          <option value="">Any</option>
          <option v-for="severity in severities" :key="severity" :value="severity">{{ severity }}</option>
        </select>
        <FieldError :errors="fieldErrors" field="minimumSeverity" />

        <label class="checkbox"><input v-model="form.enabled" type="checkbox" /> Enabled</label>

        <div v-if="editable" class="form-actions">
          <button type="submit" class="primary">{{ creating ? 'Create' : 'Save' }}</button>
          <span v-if="saved" class="status-Healthy">Saved</span>
        </div>
      </fieldset>
      <p v-if="saveError" class="error">{{ saveError }}</p>
    </form>

    <section v-if="rule && can('admin')">
      <h2>Delete</h2>
      <button v-if="!confirmingDelete" type="button" class="danger" @click="confirmingDelete = true">Delete…</button>
      <template v-else>
        <button type="button" class="danger" @click="remove">Delete this rule</button>
        <button type="button" @click="confirmingDelete = false">Cancel</button>
      </template>
    </section>
  </template>
  <p v-else class="muted">Loading…</p>
</template>
