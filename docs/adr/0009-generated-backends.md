# 0009: Generated backends

Status: accepted

## What is generated

The `aspnetcore-sqlserver` adapter writes a Clean Architecture solution in `backend`: Domain, Application,
Infrastructure, Api and tests. A Blueprint with full-stack scope adds the React application in `web`
(`react-aspnetcore-sqlserver`). Each record gets only the operations that the Blueprint confirms.

- Access rules are enforced in the API. "Only the creator" is a filter on every query, and other people's records
  answer like missing ones.
- Accounts exist only if an operation or a screen needs them. They use ASP.NET Core Identity with an HttpOnly,
  SameSite=Strict cookie, lockout, rate limiting, and a required header against forged requests.
- Designed sign-in and register screens are used if they have email and password fields. A built-in account page covers
  whatever is missing.
- All values are checked on the server. Text never becomes code: labels stay in the web application, and names used in
  code must match strict patterns.

Not generated: relationships between records, editing in the user interface, search, roles, email confirmation and
password recovery.

## One sandbox image for the whole application

`vilco-sandbox-fullstack` holds .NET, SQL Server Express, Node.js and Chromium, about 5 GB. A separate database container
would have needed a network. With everything in one container, the build keeps `--network none`. The SQL Server binary asks
for the right to use low ports, which the sandbox refuses, so the image removes that request. Nothing in the writable
folders can be started as a program.

Limits are 4 CPUs, 5 GB of memory and 10 minutes, and only one full-stack build runs at a time. A build takes about 40
seconds on the development machine.

The build ends by using the application like a person: register, sign out, sign in, fill in every form that saves a
record, and find the record through the API.

## Migrations come out of the sandbox

EF Core has to build the project to write its first migration, so that happens inside. The API accepts exactly three
migration files and `openapi.json` back, only at their expected places, and never as a replacement. A fixed timestamp
keeps repeated generations identical.

## SQL Server editions

The sandbox uses the free Express edition. The generated `compose.yaml` uses the Developer edition, which may not be used
in production.
