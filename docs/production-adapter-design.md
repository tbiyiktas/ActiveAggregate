# Production Adapter Design

The JSON adapter is intentionally single-process and educational. A production
adapter should preserve the same runtime contract while moving ownership,
transactions, idempotency and outbox processing into a transactional database
and a distributed routing layer.

## Transaction Boundary

One command turn must commit these records in one database transaction:

- aggregate state or event stream append
- aggregate version / optimistic concurrency token
- processed message receipt keyed by `MessageId`
- outbox rows for domain events
- optional durable workflow/reminder request rows created from the same turn

If any part fails, the transaction must roll back and the command may be retried.

## Minimal Relational Shape

```text
aggregates(
  aggregate_key primary key,
  aggregate_type,
  version,
  payload,
  updated_at_utc
)

processed_messages(
  message_id primary key,
  aggregate_key,
  command_type,
  payload_hash,
  is_success,
  error_code,
  error_message,
  resulting_version,
  processed_at_utc
)

outbox_messages(
  id primary key,
  aggregate_type,
  aggregate_key,
  event_type,
  payload,
  occurred_at_utc,
  created_at_utc,
  published_at_utc null
)

durable_reminders(
  reminder_id primary key,
  aggregate_key,
  command_type,
  command_payload,
  message_id unique,
  due_at_utc,
  claimed_until_utc null,
  completed_at_utc null
)
```

## Command Algorithm

1. Begin transaction.
2. Insert or read `processed_messages` by `MessageId`.
3. If the message exists with the same payload hash, return the stored receipt.
4. If the message exists with a different payload hash or aggregate key, reject it.
5. Load aggregate state with an update lock or optimistic concurrency token.
6. Execute the aggregate command.
7. Persist state and increment version when state changed.
8. Insert outbox rows for domain events.
9. Insert processed message receipt.
10. Commit transaction.

## Outbox and Reminder Processing

Outbox consumers must be idempotent. A message is marked published only after all
required handlers for the current process have completed successfully. For
distributed deployments, use row claiming or broker partition ownership to avoid
multiple nodes publishing the same event concurrently.

Reminder processing should use claim windows:

1. Claim due reminders with `claimed_until_utc`.
2. Dispatch the reminder command through the same aggregate mailbox.
3. Mark completed only when the command receipt is success or duplicate.
4. Release or let the claim expire on transient failure.

## Distributed Ownership

The current in-process dispatcher gives one active `ActorCell` per aggregate key
inside one process. A production runtime needs a partition router so a given
aggregate key is owned by one node at a time. Rebalancing must drain or fence old
owners before a new owner processes commands for the same key.
