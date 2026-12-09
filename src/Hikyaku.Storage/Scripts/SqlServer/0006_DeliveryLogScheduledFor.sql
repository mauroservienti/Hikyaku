-- When a throttled delivery is scheduled to go out, see docs/design.md section 3.5
ALTER TABLE {schema}.[DeliveryLog] ADD [ScheduledFor] datetimeoffset NULL;
