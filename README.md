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

> Status: experimental reference implementation. The runtime and JSON adapter are suitable for learning, tests and architectural evaluation. The JSON adapter is intentionally single-process and must be replaced for production or multi-node deployment.

## What is implemented

- Aggregate-keyed bounded mailboxes
- Sequential command execution for the same Aggregate
- Parallel execution for different Aggregates
- Trusted `AggregateCommandContext` with `AcceptedAtUtc`
- Expected-version checks
- State-based snapshot persistence
- Atomic state + Outbox + Processed Message file commit
- `MessageId` idempotency and payload-conflict detection
- Idle actor passivation
- Runtime mailbox metrics, rates and `ActivitySource` tracing hook
- Retryable Outbox processor
- Durable reminder scheduling through Outbox handlers
- Durable reminders routed back through the same mailbox
- CQRS projection example
- `ExamAttempt` Aggregate example
- `ExamAttemptLifecycleProcess` Process Manager example
- Domain, runtime, persistence and reminder tests
- GitHub Actions build/test/sample workflow

## Project structure

```text
src/
├── ActiveAggregate.Domain
│   └── Pure Aggregate Root, command context, result and domain-event contracts
├── ActiveAggregate.Runtime
│   └── Keyed mailboxes, virtual lifecycle, dispatcher, Outbox processor and reminder worker
├── ActiveAggregate.Persistence.Json
│   └── Dependency-free atomic snapshot/outbox/idempotency reference adapter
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
JsonFileAtomicAggregateStore
    ├── Aggregate snapshot
    ├── Outbox messages
    └── Processed Message receipt
    ↓ atomic file replacement
OutboxProcessor
    ├── CQRS Outbox Projector
    └── Expiration Reminder Scheduler
    ↓
ExamAttemptReadModel
```

The included projection is intentionally in-memory and demonstrates CQRS message flow. A production read model must persist projection state and checkpoints.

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
| Single ownership | One `ActorCell` per active Aggregate key |
| Single entry point | `ICommandDispatcher.DispatchAsync` |
| Sequential processing | Single-reader bounded channel per Aggregate |
| Synchronous interior | `AttemptQuestion` is a normal child Entity with internal mutation |
| Identity references | ExamAttempt stores IDs and snapshot state, not other Aggregate references |
| Atomic message | JSON adapter commits state, Outbox and Processed Message in one replacement |
| At-least-once/idempotency | Durable `MessageId` receipt plus payload hash |
| Virtual lifecycle | Idle actor cells are passivated and later recreated |
| No external I/O in turn | Domain handlers contain only synchronous business logic |
| Query separation | `OutboxProcessor` drives `ExamAttemptOutboxProjector` to build `ExamAttemptReadModel` |

See [`docs/ADR-001.md`](docs/ADR-001.md).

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

The JSON adapter deliberately avoids a database dependency. A production implementation should provide:

- transactional database persistence
- unique constraint on `MessageId`
- transactional Outbox
- optimistic concurrency token
- distributed partition ownership by Aggregate address
- durable broker or Inbox
- retry/dead-letter policy
- cross-process reminder claiming
- OpenTelemetry tracing and metrics
- tenant-aware routing where applicable

See [`docs/production-adapter-design.md`](docs/production-adapter-design.md) for the transaction shape and processing algorithm.

## Event Sourcing

Event Sourcing is **compatible but not required**. This repository uses current-state snapshots and Domain Events written to an Outbox. An Event-Sourced adapter can implement the same runtime contracts.

## License

MIT
