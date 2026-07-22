# Active Aggregate

A .NET 8 reference implementation of **implicit Actor/Mailbox semantics for DDD Aggregate Roots**.

The central idea is:

```text
Aggregate Root         = logical Actor identity
Aggregate object graph = Actor state
Aggregate command      = Actor message
Domain event           = transactional Actor output
AggregateId            = Actor address
```

The Domain model remains a normal synchronous object model. Channels, scheduling, activation, passivation, idempotency, persistence and Outbox handling live outside the Domain project.

> Status: experimental reference implementation. SQLite is the default persistence path for the runnable sample and production-shaped tests. The JSON adapter is obsolete and retained only as a legacy/demo reference until it can be deleted. Production or multi-node deployment still needs platform routing, rebalancing and operational hardening.

## Documentation

| Document | Version | Role |
|---|---:|---|
| [`docs/Makale.md`](docs/Makale.md) | 1.4 | Active Turkish reference article for the model and codebase alignment |
| [`docs/ADR-001.md`](docs/ADR-001.md) | 2.1 | Accepted architectural decision record |
| [`docs/production-adapter-design.md`](docs/production-adapter-design.md) | 1.1 | Production persistence, ownership and reminder adapter design |
| [`docs/archive/`](docs/archive/) | n/a | Historical article drafts kept for traceability |

## What is implemented

- Aggregate-keyed bounded mailboxes
- Sequential command execution for the same Aggregate
- Parallel execution for different Aggregates
- Trusted `AggregateCommandContext` with `AcceptedAtUtc`
- Expected-version checks
- State-based snapshot persistence
- Atomic state + Outbox + Processed Message commit
- `MessageId` idempotency and payload-conflict detection
- Idle actor passivation
- Runtime mailbox metrics, rates and `ActivitySource` tracing hook
- Optional aggregate ownership lease gate for multi-owner deployments
- Retryable Outbox processor
- Durable reminder scheduling through Outbox handlers
- Durable reminders claimed with leases and routed back through the same mailbox
- CQRS projection example
- `ExamAttempt` Aggregate example
- `ExamAttemptLifecycleProcess` Process Manager example
- Domain, runtime, persistence, SQLite and reminder tests
- GitHub Actions build/test/sample workflow

## Project structure

```text
src/
├── ActiveAggregate.Domain
│   └── Pure Aggregate Root, command context, result and domain-event contracts
├── ActiveAggregate.Runtime
│   └── Keyed mailboxes, virtual lifecycle, dispatcher, Outbox processor and reminder worker
├── ActiveAggregate.Persistence.Json
│   └── Obsolete dependency-free legacy/demo adapter
├── ActiveAggregate.Persistence.Sqlite
│   └── Transactional SQLite snapshot/outbox/idempotency/reminder/ownership adapter
├── ActiveAggregate.Examples.ExamAttempt.Domain
│   └── ExamAttempt Aggregate, Process Manager, AttemptQuestion Entity, commands and events
├── ActiveAggregate.Examples.ExamAttempt.Infrastructure
│   └── Snapshot codec, expiration reminder scheduler and CQRS read-model projector
└── ActiveAggregate.Examples.ExamAttempt.Console
    └── Runnable end-to-end sample

tests/
└── ActiveAggregate.Tests
    ├── Domain behavior tests
    ├── Runtime contract tests
    ├── Atomic persistence/idempotency tests
    └── Durable reminder tests
```

`ActiveAggregate.Persistence.Sqlite` is the default persistence adapter. It implements the runtime persistence contract with transactional SQLite tables for aggregate snapshots, Outbox rows, processed-message receipts, durable reminder claims and aggregate ownership leases.

## Requirements

- .NET 8 SDK

## Run

```bash
dotnet restore ActiveAggregate.sln
dotnet build ActiveAggregate.sln --configuration Release --no-restore
dotnet test ActiveAggregate.sln --configuration Release --no-build
dotnet run --project src/ActiveAggregate.Examples.ExamAttempt.Console --configuration Release --no-build
```

Linux/macOS:

```bash
./scripts/verify.sh
```

PowerShell:

```powershell
./scripts/verify.ps1
```

## ExamAttempt flow

```text
Candidate command
    ↓
ActiveAggregateDispatcher
    ↓ AggregateId-keyed bounded mailbox
ExamAttempt Aggregate Root
    ├── AttemptQuestion Entity
    ├── synchronous invariant checks
    └── Domain Events
    ↓
SqliteAtomicAggregateStore
    ├── Aggregate snapshot
    ├── Outbox messages
    └── Processed Message receipt
    ↓ SQLite transaction
OutboxProcessor
    ├── CQRS Outbox Projector
    └── Expiration Reminder Scheduler
    ↓
ExamAttemptReadModel
```

The console sample uses `SqliteAtomicAggregateStore` and `SqliteDurableReminderStore`.

The included projection supports in-memory operation and an optional SQLite read-model store for restartable sample projections. A production read model should persist projection state and checkpoints in its own database.

The sample demonstrates:

1. Starting an attempt from an immutable `ExamFormSnapshot`.
2. Recording an answer.
3. Retrying the same `MessageId` without repeating the business effect.
4. Submitting and calculating the score.
5. Building a query-side read model from Outbox events.
6. Expiring a second attempt using a durable reminder.
7. Retrying Outbox processing without marking messages published on handler failure.

## ADR alignment

| Axiom | Implementation |
|---|---|
| Single ownership | One `ActorCell` per active Aggregate key, with optional external ownership lease |
| Single entry point | `ICommandDispatcher.DispatchAsync` |
| Sequential processing | Single-reader bounded channel per Aggregate |
| Synchronous interior | `AttemptQuestion` is a normal child Entity with internal mutation |
| Identity references | ExamAttempt stores IDs and snapshot state, not other Aggregate references |
| Atomic message | SQLite adapter commits state, Outbox and Processed Message atomically |
| At-least-once/idempotency | Durable `MessageId` receipt plus payload hash |
| Virtual lifecycle | Idle actor cells are passivated and later recreated |
| No external I/O in turn | Domain handlers contain only synchronous business logic |
| Query separation | `OutboxProcessor` drives `ExamAttemptOutboxProjector` to build `ExamAttemptReadModel` |

See [`docs/ADR-001.md`](docs/ADR-001.md).

## Obsolete JSON Adapter

The included `JsonFileAtomicAggregateStore`, `JsonFileDurableReminderStore`, `JsonPersistenceOptions`, and `JsonFileExamAttemptReadModelStore` are marked obsolete. They are retained only to keep legacy behavior testable before deletion and are **not** the default path:

- **Single-file lock**: The actor runtime executes different Aggregate identities concurrently. The JSON adapter serializes all durable commits through one process-local file lock. This intentional bottleneck ensures atomicity for learning purposes.
- **Throughput ceiling**: Expected throughput is limited by disk I/O (typically 100s–1000s commands/sec on local drives, depending on aggregate state size and domain event volume).
- **Single process**: The JSON adapter is protected by a process-local file lock and must not be used for multi-node work.
- **No horizontal scaling**: The single JSON file and in-process scheduler cannot be shared across multiple nodes.

For production or multi-node use, implement `IAtomicAggregateTurnExecutor<TAggregate, TId, TCommand>` with a transactional database adapter. See [`docs/production-adapter-design.md`](docs/production-adapter-design.md). The included SQLite adapter is a tested reference for the database transaction, reminder claim and aggregate ownership lease shape, not a full cluster router.

## Scalability model

```text
Same Aggregate:      serial
Different Aggregates: parallel
```

Adding workers or nodes increases throughput across Aggregate keys, not inside one hot Aggregate. Monitor at least:

- mailbox depth
- oldest message age
- message arrival rate
- message processing rate
- command latency
- active actor count

The runtime exposes an in-process snapshot for active actor count, pending mailbox depth, oldest pending message age, enqueue/processed counters, and aggregate-level message rates. It also exposes an `ActivitySource` named `ActiveAggregate.Runtime` for tracing command turns. A production adapter should export these values through OpenTelemetry or the platform monitoring stack.

## Production adapter checklist

The SQLite adapter stays intentionally small. A production implementation should provide:

- transactional database persistence
- unique constraint on `MessageId`
- transactional Outbox
- optimistic concurrency token
- distributed partition ownership by Aggregate address
- durable broker or Inbox
- retry/dead-letter policy
- cross-process reminder claiming and lease renewal
- OpenTelemetry tracing and metrics
- tenant-aware routing where applicable

See [`docs/production-adapter-design.md`](docs/production-adapter-design.md) for the transaction shape and processing algorithm.

## Event Sourcing

Event Sourcing is **compatible but not required**. This repository uses current-state snapshots and Domain Events written to an Outbox. An Event-Sourced adapter can implement the same runtime contracts.

## License

MIT
