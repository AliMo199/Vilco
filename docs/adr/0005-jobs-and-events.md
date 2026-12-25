# 0005: Jobs and events

Status: accepted

- Jobs live in SQL Server. Workers claim them with an expiring lease, so another worker recovers a crashed worker's job.
  `RowVersion` stops a worker that lost its lease from saving results.
- A job's changes and its result are saved in one transaction. Handlers must be idempotent.
- Events are saved with the change that caused them, then published to the `vilco.events` RabbitMQ topic exchange at
  least once. Consumers must ignore event IDs they have already handled.
- The worker currently runs inside the API process and handles trusted platform jobs only. `Workers:Enabled` turns it
  off per instance. Generated code must never run there.
