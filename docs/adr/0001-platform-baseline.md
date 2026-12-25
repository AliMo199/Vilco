# 0001: Platform baseline

Status: accepted

- The API is a modular monolith in four projects. Domain has no dependencies. Application may use EF Core's
  provider-neutral API, but not SQL Server or ASP.NET Core. Tests enforce this.
- .NET 11 and SQL Server are used as specified. All packages are stable releases.
- TypeScript is pinned to 6.0 because `typescript-eslint` 8 does not support 7.x yet.
- Tests use xunit v3 on Microsoft Testing Platform, because xunit 4.x no longer runs on VSTest with this SDK.
- Redis is not included. Nothing needs it yet.
