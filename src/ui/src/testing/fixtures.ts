import type { Destination } from '../api/destinations'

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
  createdAt: '2026-03-01T00:00:00Z',
  updatedAt: '2026-03-01T00:00:00Z',
}
