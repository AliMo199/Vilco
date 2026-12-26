# Vilco

Vilco turns screenshots and design files into a reviewed application blueprint, then into tested source code.
Today it goes from uploaded screens to a tested application as a ZIP: React, ASP.NET Core and SQL Server. See
[docs/IMPLEMENTATION_STATUS.md](docs/IMPLEMENTATION_STATUS.md) for what works and what does not yet.

## Layout

| Path | Contents |
|---|---|
| `src/platform` | ASP.NET Core API: Domain, Application, Infrastructure, Api |
| `apps/web` | React web app and Playwright tests |
| `services` | Python services: design processor, AI orchestrator, generation engine and execution service |
| `tests` | Backend unit and integration tests |
| `contracts` | Versioned schemas shared between components |
| `deploy` | Production containers |
| `docs` | Status and architecture decisions |
| `Vilco_AI_Engineering_Pack` | Product specification |

## Run it

You need the .NET SDK 11.0.101 or later, Node.js 26 and Python 3.13. If PowerShell blocks `npm`, use `npm.cmd`.

```
npm install --prefix apps/web
node scripts/setup-services.mjs
node scripts/dev.mjs
```

Open http://localhost:5173. Generating applications also needs Docker, because generated code is only ever built in a
sealed container. The setup script builds two images (about 7 GB together). Give Docker
at least 6 GB of memory. Run the script again after you start Docker or
update the project. Everything else works without Docker.

After a build, the API asks OSV.dev about known security problems in the generated packages. It sends only public
package names and versions. Set `DependencyScan__Enabled=false` to turn this off.

This uses SQL Server LocalDB (Windows), stores files in `.local/objects`, and writes
emails, including confirmation and reset links, to `.local/mail`.

To use SQL Server, RabbitMQ, MinIO and the Python services in Docker instead:

```
node scripts/init-env.mjs
docker compose up -d --build --wait
node scripts/dev.mjs --services
```

`docker compose down` stops the services. Adding `-v` also deletes their data. `.env` holds the passwords, so if you
delete it you must also delete the data.

## Run it for others

See [docs/operations.md](docs/operations.md) for deployment, limits, retention, backups and monitoring.
`node scripts/check-deployment.mjs` tries the production containers on your computer.

## Use an AI provider

Analysis works without one. To offer an external provider, run `node scripts/init-env.mjs`, then set these in `.env`
and restart:

```
VILCO_AI_PROVIDER=anthropic
VILCO_AI_API_KEY=your key
```

Use `openai` for OpenAI. An organization admin must still allow the provider in the app before any screen is sent.
Each analysis stops starting new screens once it has cost about $2 (`Analysis:MaxCostPerRunUsd`).

## Test it

```
dotnet test --solution Vilco.slnx      # LocalDB; external-service tests are skipped
node scripts/test-services.mjs         # everything, against the Docker services
services/.venv/Scripts/python -m pytest services     # bin/python on Linux and macOS
npm run lint --prefix apps/web
npm test --prefix apps/web
npm run e2e --prefix apps/web          # first run: npx playwright install chromium
node scripts/load-test.mjs             # speed, against the Docker services
```

## Change the database

```
dotnet tool restore
dotnet ef migrations add <Name> -p src/platform/Vilco.Infrastructure -s src/platform/Vilco.Infrastructure -o Persistence/Migrations
```

Development applies migrations at startup. Other environments must apply them as a deployment step.
