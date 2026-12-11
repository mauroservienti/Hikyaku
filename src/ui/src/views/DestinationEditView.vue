<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { RouterLink, useRouter } from 'vue-router'
import FieldError from '../components/FieldError.vue'
import { ApiError } from '../api/http'
import { useApi } from '../api/inject'
import { emptyForm, toForm, toRequest, type Destination, type DestinationForm, type TestResult } from '../api/destinations'
import { can } from '../session'

/** The destination to edit, or undefined to create one. */
const props = defineProps<{ id?: string }>()

const api = useApi()
const router = useRouter()

const creating = computed(() => props.id === undefined)
const editable = computed(() => (creating.value ? can('admin') : can('writer')))
const defaultMode = computed(() => (form.value.type === 'Zapier' ? 'Suppress' : 'Throttle'))
const effectiveMode = computed(() => form.value.limitMode || defaultMode.value)

const destination = ref<Destination>()
const form = ref<DestinationForm>(emptyForm())
const loadError = ref<string>()
const saveError = ref<string>()
const fieldErrors = ref<Record<string, string[]>>({})
const saving = ref(false)
const saved = ref(false)
const testing = ref(false)
const testResult = ref<TestResult>()
const testError = ref<string>()
const confirmingDelete = ref(false)

onMounted(async () => {
  if (props.id === undefined) {
    return
  }
  try {
    destination.value = await api.get<Destination>(`/api/destinations/${props.id}`)
    form.value = toForm(destination.value)
  } catch (e) {
    loadError.value = e instanceof ApiError && e.status === 404 ? 'This destination doesn’t exist.' : (e as Error).message
  }
})

function addHeader() {
  form.value.headers.push({ name: '', value: '', stored: false })
}

function removeHeader(index: number) {
  form.value.headers.splice(index, 1)
}

async function save() {
  saving.value = true
  saved.value = false
  saveError.value = undefined
  fieldErrors.value = {}
  try {
    const request = toRequest(form.value)
    if (props.id === undefined) {
      const created = await api.send<Destination>('POST', '/api/destinations', request)
      await router.push(`/destinations/${created.id}`)
      return
    }
    destination.value = await api.send<Destination>('PUT', `/api/destinations/${props.id}`, request)
    form.value = toForm(destination.value)
    saved.value = true
  } catch (e) {
    saveError.value = (e as Error).message
    fieldErrors.value = e instanceof ApiError ? e.errors : {}
  } finally {
    saving.value = false
  }
}

async function test() {
  testing.value = true
  testResult.value = undefined
  testError.value = undefined
  try {
    testResult.value = await api.send<TestResult>('POST', `/api/destinations/${props.id}/test`)
  } catch (e) {
    testError.value = (e as Error).message
  } finally {
    testing.value = false
  }
}

function describe(result: TestResult): string {
  let text = result.outcome
  if (result.httpStatus) {
    text += `: HTTP ${result.httpStatus}`
  }
  if (result.errorCategory) {
    text += ` (${result.errorCategory})`
  }
  if (result.durationMs !== null) {
    text += `, ${result.durationMs} ms`
  }
  return text
}

async function remove() {
  try {
    await api.send('DELETE', `/api/destinations/${props.id}`)
    await router.push('/destinations')
  } catch (e) {
    saveError.value = (e as Error).message
    confirmingDelete.value = false
  }
}
</script>

<template>
  <p><RouterLink to="/destinations">← Destinations</RouterLink></p>
  <h1>{{ creating ? 'New destination' : (destination?.name ?? 'Destination') }}</h1>

  <p v-if="loadError" class="error">{{ loadError }}</p>
  <template v-else-if="creating || destination">
    <p v-if="destination && !destination.secretsReadable" class="error">
      The secrets of this destination can't be decrypted with the current key ring. Enter the URL again to replace them.
    </p>

    <form class="form" @submit.prevent="save">
      <fieldset :disabled="!editable || saving">
        <label for="name">Name</label>
        <input id="name" v-model="form.name" required maxlength="200" />
        <FieldError :errors="fieldErrors" field="name" />

        <label for="type">Type</label>
        <select id="type" v-model="form.type">
          <option value="Zapier">Zapier</option>
          <option value="Webhook">Webhook</option>
        </select>
        <FieldError :errors="fieldErrors" field="type" />

        <label for="url">URL</label>
        <input
          id="url"
          v-model="form.url"
          type="url"
          autocomplete="off"
          :required="creating"
          :placeholder="destination?.url ? `${destination.url} (unchanged)` : 'https://'"
        />
        <p class="hint muted">
          The URL is a secret: it's stored encrypted and never shown again.
          <template v-if="!creating">Leave it empty to keep the current one.</template>
        </p>
        <FieldError :errors="fieldErrors" field="url" />

        <label class="checkbox"><input v-model="form.enabled" type="checkbox" /> Enabled</label>
        <label class="checkbox">
          <input v-model="form.includeExceptionText" type="checkbox" /> Include exception text in payloads
        </label>

        <label class="checkbox"><input v-model="form.limited" type="checkbox" /> Limit deliveries</label>
        <template v-if="form.limited">
          <div class="rate-limit">
            <label for="limit-count">At most</label>
            <input id="limit-count" v-model.number="form.limitCount" type="number" min="1" max="10000" required />
            <label for="limit-window">deliveries every</label>
            <input id="limit-window" v-model.number="form.limitWindow" type="number" min="1" required />
            <select v-model="form.limitWindowUnit" aria-label="Window unit">
              <option value="seconds">seconds</option>
              <option value="minutes">minutes</option>
              <option value="hours">hours</option>
            </select>
          </div>

          <label for="limit-mode">Over the limit</label>
          <select id="limit-mode" v-model="form.limitMode">
            <option value="">Default: {{ defaultMode === 'Suppress' ? 'suppress' : 'throttle' }} for {{ form.type === 'Zapier' ? 'Zapier' : 'webhooks' }}</option>
            <option value="Suppress">Suppress: don't send, and report the count with the next delivery</option>
            <option value="Throttle">Throttle: send later, when the limit allows</option>
          </select>

          <template v-if="effectiveMode === 'Throttle'">
            <label for="limit-max-delay">Maximum delay, in hours</label>
            <input id="limit-max-delay" v-model.number="form.limitMaxDelayHours" type="number" min="1" max="168" placeholder="24" />
            <p class="hint muted">A delivery that would wait longer is suppressed instead.</p>
          </template>
        </template>
        <FieldError :errors="fieldErrors" field="rateLimit" />

        <template v-if="form.type === 'Webhook'">
          <label for="signing-secret">Signing secret</label>
          <input
            id="signing-secret"
            v-model="form.signingSecret"
            type="password"
            autocomplete="new-password"
            :disabled="form.removeSigningSecret"
            :placeholder="destination?.hasSigningSecret ? '•••••••• (unchanged)' : 'None'"
          />
          <label v-if="destination?.hasSigningSecret" class="checkbox">
            <input v-model="form.removeSigningSecret" type="checkbox" /> Remove the signing secret
          </label>
          <FieldError :errors="fieldErrors" field="signingSecret" />

          <label>Headers</label>
          <div v-for="(header, index) in form.headers" :key="index" class="header-row">
            <input v-model="header.name" :aria-label="`Header ${index + 1} name`" placeholder="Name" :readonly="header.stored" />
            <input
              v-model="header.value"
              type="password"
              autocomplete="off"
              :aria-label="`Header ${index + 1} value`"
              :placeholder="header.stored ? '•••••••• (unchanged)' : 'Value'"
            />
            <button type="button" @click="removeHeader(index)">Remove</button>
          </div>
          <button type="button" @click="addHeader">Add a header</button>
          <FieldError :errors="fieldErrors" field="headers" />
        </template>

        <div v-if="editable" class="form-actions">
          <button type="submit" class="primary">{{ creating ? 'Create' : 'Save' }}</button>
          <span v-if="saved" class="status-Healthy">Saved</span>
        </div>
      </fieldset>
      <p v-if="saveError" class="error">{{ saveError }}</p>
    </form>

    <p v-if="destination">
      <RouterLink :to="{ path: '/rules', query: { destination: destination.id } }">Rules for this destination</RouterLink>
    </p>

    <section v-if="destination && can('writer')">
      <h2>Test</h2>
      <p class="muted">Sends a sample MessageFailed marked as a test. It's sent once, even to a disabled destination.</p>
      <button type="button" :disabled="testing" @click="test">{{ testing ? 'Sending…' : 'Send a test notification' }}</button>
      <p v-if="testError" class="error">{{ testError }}</p>
      <p v-if="testResult" :class="testResult.outcome === 'Delivered' ? 'status-Healthy' : 'status-Unhealthy'">{{ describe(testResult) }}</p>
    </section>

    <section v-if="destination && can('admin')">
      <h2>Delete</h2>
      <p class="muted">Deleting a destination deletes its rules too.</p>
      <button v-if="!confirmingDelete" type="button" class="danger" @click="confirmingDelete = true">Delete…</button>
      <template v-else>
        <button type="button" class="danger" @click="remove">Delete {{ destination.name }}</button>
        <button type="button" @click="confirmingDelete = false">Cancel</button>
      </template>
    </section>
  </template>
  <p v-else class="muted">Loading…</p>
</template>
