# Contributing

1. Create a focused branch.
2. Keep Domain projects independent from runtime and persistence packages.
3. Add or update tests for every behavioral change.
4. Run `scripts/verify.sh` or `scripts/verify.ps1`.
5. Explain architectural consequences in the pull request.

Changes that weaken per-Aggregate serialization, idempotency or atomic state/Outbox/Processed Message persistence require an ADR update.
