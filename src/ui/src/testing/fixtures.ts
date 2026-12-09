import type { Destination } from '../api/destinations'
import type { HealthReport } from '../api/health'

export const webhook: Destination = {
  id: 'd1',
  name: 'Ops',
  type: 'Webhook',
  enabled: true,
  includeExceptionText: false,
  payloadSchemaVersion: 1,
  url: 'https://receiver.example.com/••••',
  hasSigningSecret: true,
  headers: { 'X-Api-Key': '••••' },
  secretsReadable: true,
  rateLimit: null,
  createdAt: '2026-03-01T00:00:00Z',
  updatedAt: '2026-03-01T00:00:00Z',
}

export const healthyReport: HealthReport = {
  status: 'Healthy',
  checkedAt: '2026-03-01T12:00:00Z',
  instance: { version: '0.1.0', startedAt: '2026-03-01T10:00:00Z', endpointName: 'Hikyaku', transportType: 'RabbitMQ.QuorumConventionalRouting', storageType: 'PostgreSQL' },
  transport: { status: 'Healthy', description: null, endpointStarted: true, inputQueue: 'Hikyaku', lastMessageReceivedAt: '2026-03-01T11:59:00Z', lastCriticalErrorAt: null, lastCriticalError: null },
  database: { status: 'Healthy', description: null, reachable: true, roundTripMs: 3, pendingScripts: [] },
  serviceControl: { status: 'Healthy', description: null, url: 'https://servicecontrol.example.com/', lastEventAt: '2026-03-01T11:59:00Z', lastEvents: { MessageFailed: '2026-03-01T11:59:00Z' }, noEventsWarningAfter: '1.00:00:00', reachable: true, quietSince: null },
  deliveries: { status: 'Healthy', description: null, consecutiveFailuresWarning: 5, destinations: [{ destinationId: 'd1', name: 'Ops', enabled: true, lastSuccessAt: '2026-03-01T11:59:00Z', lastFailureAt: null, consecutiveFailures: 0, lastHour: { Delivered: 3 }, last24Hours: { Delivered: 10, Rejected: 1 }, waiting: 0, waitingUntil: null }] },
  errorQueue: { status: 'Healthy', description: null, unacknowledged: 0 },
  secrets: { status: 'Healthy', description: null, activeKeyExpiresAt: '2026-05-30T00:00:00Z' },
}
