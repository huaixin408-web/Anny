# Test Tracking

Internal ASP.NET Core application for unified test-team task tracking and read-only Azure DevOps Server synchronization.

- `src/TestTracking.Web`: Razor Pages dashboard, meeting view and authenticated site API.
- `src/TestTracking.Application`: unified queries and task commands.
- `src/TestTracking.Infrastructure`: EF Core, SQL Server snapshots, audit and concurrency.
- `src/TestTracking.Tfs`: Azure DevOps Server 2020/2022 read-only adapter and atomic synchronization.

For Windows Server/IIS setup, security prerequisites, configuration and pilot acceptance, see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).
