#!/usr/bin/env bash
set -euo pipefail

connection_string="${TESTTRACKING_SQLSERVER_CONNECTION:-}"
if [[ -z "$connection_string" ]]; then
  echo "SKIP: TESTTRACKING_SQLSERVER_CONNECTION is not set; SQL Server integration tests were not run."
  exit 0
fi

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet_command="${DOTNET_COMMAND:-dotnet}"
exec "$dotnet_command" test \
  "$repository_root/tests/TestTracking.SqlServerIntegrationTests/TestTracking.SqlServerIntegrationTests.csproj" \
  --configuration Release
