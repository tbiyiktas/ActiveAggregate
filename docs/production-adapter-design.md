# Production Adapter Design

**Version:** 1.1  
**Date:** 2026-07-22  
**Status:** Reference production adapter design

The JSON adapter is obsolete and retained only as a legacy/demo reference. The
SQLite adapter is the default tested reference for the relational transaction
shape, including durable reminder claim windows and aggregate ownership leases.
A production adapter should preserve the same runtime contract while moving
ownership, idempotency and outbox processing into a transactional database and
a distributed routing layer.

## Transaction Boundary

One command turn must commit these records in one database transaction:

- aggregate state or event stream append
- aggregate version / optimistic concurrency token
- processed message receipt keyed by `MessageId`
- outbox rows for domain events
- optional durable workflow/reminder request rows created from the same turn

If any part fails, the transaction must roll back and the command may be retried.

The reference implementation schedules ExamAttempt expiration reminders from an
Outbox event handler rather than directly inside the aggregate transaction. This
is still reliable because the aggregate turn first commits the Outbox row
atomically, and the Outbox handler is retried until the reminder row is written.
A production adapter may also write workflow/reminder request rows directly in
the same transaction when that workflow is part of the command turn contract.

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
  message_id,
  event_type,
  payload,
  occurred_at_utc,
  created_at_utc,
  published_at_utc null
)

durable_reminders(
  reminder_id primary key,
  aggregate_id_payload,
  command_type,
  command_payload,
  message_id unique,
  due_at_utc,
  claimed_by null,
  claimed_until_utc null,
  completed_at_utc null
)

aggregate_ownership(
  aggregate_key primary key,
  aggregate_id_payload,
  owner_id,
  lease_until_utc,
  fencing_token,
  updated_at_utc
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

`outbox_messages.id` is the unique domain-event id. `message_id` links the event
to the command turn and must not be unique because one command can emit multiple
domain events.

Reminder processing uses claim windows:

1. Claim due reminders with `claimed_by` and `claimed_until_utc`.
2. Dispatch the reminder command through the same aggregate mailbox.
3. Mark completed only when the command receipt is success or duplicate and the worker still owns the lease.
4. Release or let the claim expire on transient failure.

The SQLite reminder store implements this as a transactional reference. A stale
worker cannot complete a reminder after another owner has claimed it or after
its lease has expired.

## Current SQLite Reference Coverage

The included SQLite adapter is intentionally small but now covers the key
production-shaped contracts:

- aggregate state, version, Outbox and Processed Message receipt in one transaction,
- duplicate `MessageId` replay and payload-conflict rejection,
- multiple Outbox events for one command message,
- due reminder claim with `claimed_by` / `claimed_until_utc`,
- stale reminder completion rejection,
- aggregate ownership acquire with lease expiry and fencing token,
- dispatcher rejection with `Aggregate.NotOwned` when another owner holds the lease.

It does not implement a cluster router, broker-backed Inbox, schema migrations,
dead-letter queues, automatic rebalance, OpenTelemetry export or tenant/security
policy. Those are production platform responsibilities.

## Distributed Ownership

The in-process dispatcher gives one active `ActorCell` per aggregate key inside
one process. For multi-owner deployments, configure an `IAggregateOwnershipStore`
so each command turn must acquire an aggregate-key lease before it executes.
The SQLite ownership store implements the reference lease table and fencing
token.

A full production runtime still needs a platform router so commands normally go
to the current owner instead of being rejected with `Aggregate.NotOwned`.
Rebalancing must drain or fence old owners before a new owner processes commands
for the same key.

## Version History

| Version | Date | Notes |
|---|---:|---|
| 1.1 | 2026-07-22 | Clarified SQLite default, reminder scheduling paths, ownership lease coverage and production gaps. |
| 1.0 | 2026-07-16 | Initial production adapter transaction shape. |
