# .NET 10 Platform and Migration Research

## Summary

- .NET 10 is LTS with three years support. Local machine has SDK 10.0.204.
- ASP.NET Core can host Razor Pages, JSON endpoints, health checks, and multiple `BackgroundService` workers in one process.
- `TimeProvider` plus `FakeTimeProvider` replaces custom clocks and real sleeps.
- `NpgsqlDataSource` is the recommended Npgsql entry point. Dapper adds typed async mapping while preserving raw parameterized SQL.
- Preserve the five existing SQL migrations and PostgreSQL schema. Do not introduce EF migrations.
- Port behavior, contracts, assets, and test scenarios. Do not redesign product behavior.

## Recommended Stack

| Concern | Choice | Reason |
|---|---|---|
| Runtime | .NET 10 / C# 14 | Team standard; LTS; installed locally |
| Host | ASP.NET Core Web SDK | Web + hosted workers in one process |
| UI | Razor Pages + existing vanilla JS/CSS | Closest Jinja2 equivalent; no frontend rewrite/build |
| Data | NpgsqlDataSource + Dapper | Keep raw SQL/schema; cancellation-aware async access |
| Config | Options validation + immutable runtime record | Fail-fast bootstrap; DB overlay stays secret-free |
| Time | TimeProvider | Deterministic lifecycle/batching tests |
| SMTP | MailKit | Async SMTP + STARTTLS; avoid legacy SmtpClient |
| Tests | xUnit + WebApplicationFactory + Testcontainers | Unit, API and real-infra integration/E2E |
| CI | setup-dotnet + dotnet restore/build/test/format | Native .NET gates |

## Primary Sources

- Microsoft: https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/overview
- Microsoft: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/host/hosted-services?view=aspnetcore-10.0
- Microsoft: https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/health-checks?view=aspnetcore-10.0
- Microsoft: https://learn.microsoft.com/en-us/dotnet/core/extensions/timeprovider-testing
- Microsoft: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/startup?view=aspnetcore-10.0
- Npgsql: https://www.npgsql.org/doc/types/json.html
- Dapper: https://github.com/DapperLib/Dapper/blob/main/Readme.md

## Migration Constraints

- Existing Python implementation and 229 tests are executable specification, not production co-runtime.
- Preserve endpoint paths, JSON field names, status codes, HTML routes, CSS/JS selectors, PostgreSQL tables/indexes, env names, config precedence, alert wording, and lifecycle semantics.
- Do not run Python and .NET pollers simultaneously against the same DB/RabbitMQ.
- Remove Python only after parity tests and a controlled DB compatibility rehearsal pass.

## Rejected Alternatives

- **EF Core:** migration conversion and schema drift risk without product value.
- **Blazor:** rewrites working frontend; violates parity-only scope.
- **Separate microservices:** breaks single-process constraint and adds deployment cost.
- **NativeAOT:** trimming/reflection risk without measured need.

## Unresolved Questions

- None blocking planning. Dapper, Razor Pages, same repository, and shared-login parity are implementation defaults. Revisit only via ADR before phase 1 exits.
