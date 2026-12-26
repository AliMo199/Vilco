# Running Vilco

## What you need

- A server with Docker for Vilco, and a second one for the execution service, which runs generated code. Never put both
  on one server when people you do not know can sign up ([0008](adr/0008-generation-and-sandbox.md)).
- SQL Server 2025, S3-compatible storage, RabbitMQ and any SMTP provider
- A domain that points to the first server, with ports 80 and 443 open

`node scripts/check-deployment.mjs` starts the production containers on your own computer with throwaway databases,
checks them from outside, and removes them.

## Deploy

1. Copy `deploy/.env.example` to `deploy/.env` and fill it in. Only you should be able to read the copy.
2. Create two database logins. The API needs `db_datareader` and `db_datawriter`. The one for migrations needs `db_owner`.
3. Start the execution service on its server, from the folder `services`, with the same `VILCO_SERVICE_KEY`:
   `.venv/bin/python -m uvicorn --factory vilco_services.execution.app:create --host <private address> --port 5096`.
   Reach it through a private network only. Whoever holds the key can start containers there.
4. Run `docker compose -f deploy/compose.yaml up -d --build`. It changes the database first, then starts Vilco.

To update, make a backup, get the new version, and run the last command again. To go back, start the old version. If the
update changed tables, restore the backup as well.

Set `DataProtection__CertificatePath` and `DataProtection__CertificatePassword` to encrypt the keys that protect
sessions and links. Without them, the keys are readable files in the volume `keys`.

## AI models

Organizations connect their own AI service, so there is nothing to set up. Leave `VILCO_AI_ALLOW_PRIVATE` at `false`, unless
everyone who can sign up may also reach your private network. With `true`, people can use models on servers in it.

Keys of AI services are encrypted with the data protection keys. Back up the volume `keys`, or people have to enter their
keys again after a restore.

The execution service needs to reach `registry.npmjs.org` to check existing npm projects. It keeps the packages in
`VILCO_PACKAGE_CACHE`, which you can empty at any time.

## Limits

Settings are environment variables of the API. Vilco's owner confirmed the defaults, except the one for code changes.

| Setting | Default | For each |
|---|---|---|
| `Quotas__MaxProjects` | 100 | organization |
| `Quotas__MaxStorageBytes` | 5 GB of uploads and downloads | organization |
| `Quotas__MaxScreensPerMonth` | 2,000 | organization |
| `Quotas__MaxGenerationsPerMonth` | 200, with repairs | organization |
| `Quotas__MaxCodeChangesPerMonth` | 500 | organization |
| `Quotas__MaxRunningGenerations` | 3 | organization |
| `Quotas__MaxAiCostPerMonthUsd` | 50 | organization |
| `RateLimits__AuthPerMinute` | 20 sign-in requests | address |
| `RateLimits__StartsPerMinute` | 20 analyses and generations | person |
| `RateLimits__RequestsPerMinute` | 1,200 | person or address |

## What is kept, and for how long

| Data | Kept |
|---|---|
| Designs, blueprints, generated applications, uploaded code | Until someone deletes them or their project |
| Deleted projects and organizations | Gone from the app at once. Files and rows follow within minutes. An empty row stays. |
| Deleted accounts | Name, address and password are removed at once. An empty row stays. |
| Published events | 7 days (`Retention__PublishedEventDays`) |
| Finished background jobs | 30 days (`Retention__FinishedJobDays`) |
| Audit history, without content | 365 days (`Retention__AuditDays`) |
| Usage and costs, without names | Not deleted |
| Backups | You decide. Deleted data lives on in them, so 30 days is a good limit. |

Deleting a design does not change blueprints that quote its text, because approved versions are fixed. Deleting the
project removes them too.

## Backups

For the Docker services on one computer:

```
node scripts/backup.mjs create
node scripts/backup.mjs verify <folder>
node scripts/backup.mjs restore <folder> --yes
```

`verify` restores into a temporary database and storage, checks the database, and compares uploads and downloads with
their checksums. A backup that was never verified is a hope. Backups are not encrypted and hold everything people
uploaded. The default folder `.local/backups` may be synchronized to a cloud, for example by OneDrive, so choose another
one for real data.

In production, use the backups of your database and storage providers, with point-in-time restore for the database and
versioning for the bucket. Restore the database to a moment slightly before the storage. Extra files do no harm, while
missing ones do. After a restore, repeat the deletions that people made since then.

## Monitoring

Set `VILCO_OTLP_ENDPOINT` to an OpenTelemetry collector. Without it, nothing is sent. Metrics and traces hold no names,
texts, links or addresses. Logs are JSON on the output of the containers.

| Watch | Alert when | Likely reason |
|---|---|---|
| `/health/ready` of the API, from inside | not 200 for 2 minutes | database, storage or RabbitMQ is down |
| `http.server.request.duration`, status 5xx | more than 1% for 5 minutes | see the log, search for the correlation ID |
| `vilco.jobs.oldest_waiting` | more than 300 s | too little capacity, or a service is down |
| `vilco.jobs.finished`, status Failed | more than 5 in 10 minutes | see the log for the job type |
| `vilco.generations.finished`, status Failed | more than 20% in an hour | the execution service, or a broken template |
| `vilco.outbox.waiting` | more than 0 for 10 minutes | RabbitMQ |
| `vilco.purges.overdue` | more than 0 | storage refuses deletions. People asked for this data to go, so act. |
| `vilco.ai.cost` | above your daily budget | unusual use |
| `vilco.quota.rejections` | sudden rise | someone needs more, or misuses the service |

## Speed

`node scripts/load-test.mjs 50 60` fills a separate database with 50,000 projects and lets 50 people work for a minute.
On the development machine, with everything on it, 95% of read requests took less than 50 ms.

## Security checks

| Command | Looks for |
|---|---|
| `dotnet list Vilco.slnx package --vulnerable --include-transitive` | .NET packages |
| `npm audit --prefix apps/web` | npm packages |
| `node scripts/audit-python.mjs` | Python packages, with accepted exceptions and their reasons |
| a scanner such as Trivy on `vilco-api`, `vilco-web`, `vilco-services` | operating system packages in the images |

Run them every week and rebuild the images with `--pull`, because fixes arrive in the base images.
