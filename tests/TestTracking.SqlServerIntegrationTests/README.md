# SQL Server integration tests

These tests are intentionally outside the ordinary `TestTracking.sln` test run. They require a real SQL Server database and do not add Testcontainers.

Set `TESTTRACKING_SQLSERVER_CONNECTION` to a dedicated, empty disposable integration database connection string, then run:

```sh
./scripts/test-sqlserver.sh
```

When the variable is not set, the script prints an explicit `SKIP` message and exits successfully without running a test process. The test helper also reports the same skip reason when invoked directly.

The integration assembly disables test parallelization because all tests share the configured database.
