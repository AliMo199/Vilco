# Vilco

Vilco turns screenshots and design files into a reviewed application blueprint, then into tested source code.
Today it covers accounts, organizations, projects and secure design uploads. See
[docs/IMPLEMENTATION_STATUS.md](docs/IMPLEMENTATION_STATUS.md) for what works and what does not yet.

## Layout

| Path | Contents |
|---|---|
| `src/platform` | ASP.NET Core API: Domain, Application, Infrastructure, Api |
| `apps/web` | React web app and Playwright tests |
| `tests` | Backend unit and integration tests |
| `docs` | Status and architecture decisions |
| `Vilco_AI_Engineering_Pack` | Product specification |

## Run it

You need the .NET SDK 11.0.101 or later and Node.js 26. If PowerShell blocks `npm`, use `npm.cmd`.

```
npm install --prefix apps/web
node scripts/dev.mjs
```

Open http://localhost:5173. This uses SQL Server LocalDB (Windows), stores files in `.local/objects`, and writes
emails, including confirmation and reset links, to `.local/mail`.

To use SQL Server, RabbitMQ and MinIO in Docker instead:

```
node scripts/init-env.mjs
docker compose up -d --wait
node scripts/dev.mjs --services
```

`docker compose down` stops the services. Adding `-v` also deletes their data. `.env` holds the passwords, so if you
delete it you must also delete the data.

## Test it

```
dotnet test --solution Vilco.slnx      # LocalDB; external-service tests are skipped
node scripts/test-services.mjs         # everything, against the Docker services
npm run lint --prefix apps/web
npm test --prefix apps/web
npm run e2e --prefix apps/web          # first run: npx playwright install chromium
```

## Change the database

```
dotnet tool restore
dotnet ef migrations add <Name> -p src/platform/Vilco.Infrastructure -s src/platform/Vilco.Infrastructure -o Persistence/Migrations
```

Development applies migrations at startup. Other environments must apply them as a deployment step.
