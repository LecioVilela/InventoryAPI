# InventoryAPI

## PostgreSQL integration tests

- After changing persistence, database queries, migrations, or features backed by PostgreSQL, run `./scripts/test-postgres.sh` from the repository root before wrapping up.
- The suite uses the local `inventory_test` database and dedicated roles. See [PostgreSQL setup](docs/postgresql.md) for prerequisites. Keep credentials in the existing local configuration.
- If execution is blocked, report the specific blocker and distinguish it from a test failure. Use the existing isolated test database for validation.

## Local EF Core migrations

- For EF Core changes, use the remote `manage-ef-migrations` skill when present at the session's pinned revision. Follow this local workflow independently of skill availability.
- Standing authorization covers reviewed additive migrations on local `inventory_test` and `inventory_dev` using their dedicated migration roles. Preserve existing records. Obtain explicit approval for destructive changes, data rewrites, privilege expansion and remote deployments.
- Check for pending model changes. Generate any needed migration in the existing Infrastructure migrations directory, inspect the SQL and snapshot, and register the reviewed additive ID in `LocalMigrations.Reviewed` in the same change. Treat reviewed migrations as immutable. Never register an ID just to silence a startup error.
- Run `./scripts/test-postgres.sh` first. Its NUnit setup migrates the isolated test database. Verify the local InventoryAPI launch profile against development after successful tests. Report each database separately, including any blocked validation.
