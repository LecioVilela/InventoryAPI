# InventoryAPI

## PostgreSQL integration tests

- After changing persistence, database queries, migrations, or features backed by PostgreSQL, run `./scripts/test-postgres.sh` from the repository root before wrapping up.
- The suite uses the local `inventory_test` database and dedicated roles. See [PostgreSQL setup](docs/postgresql.md) for prerequisites. Keep credentials in the existing local configuration.
- If execution is blocked, report the specific blocker and distinguish it from a test failure. Use the existing isolated test database for validation.
