#!/bin/sh
set -eu

script_dir=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd -P)
cd "$script_dir/.."

if ! command -v pg_isready >/dev/null 2>&1; then
    echo "pg_isready is required. Add the PostgreSQL client tools to PATH." >&2
    exit 1
fi

if ! pg_isready -h 127.0.0.1 -p 5432 -t 3; then
    echo "Cannot reach PostgreSQL at 127.0.0.1:5432. Check the local service and this session's network permissions." >&2
    exit 1
fi

INVENTORY_POSTGRES_TESTS=1 exec dotnet test \
    tests/Inventory.IntegrationTests/Inventory.IntegrationTests.csproj \
    --filter 'TestCategory=PostgreSQL'
