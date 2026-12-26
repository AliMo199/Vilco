// Measures the API with a filled database and many people at once. Uses the Docker services, a database of its own and a
// release build, and removes the database afterwards.
//
//   node scripts/load-test.mjs [people=50] [seconds=60]
import { spawn, spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { loadEnv } from "./load-env.mjs";
import { samplePng } from "./sample-png.mjs";

const people = Number(process.argv[2] ?? 50);
const seconds = Number(process.argv[3] ?? 60);
const root = fileURLToPath(new URL("..", import.meta.url));
const origin = "http://127.0.0.1:5088";
const settings = loadEnv();
const limits = { read: 500, write: 1000 };
const times = new Map();
const errors = new Map();

function sql(query, database = "VilcoLoad") {
  const command =
    '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -b -h -1 -W -I -d "$0" -i /dev/stdin';
  const result = spawnSync("docker", ["compose", "exec", "-T", "sqlserver", "bash", "-c", command, database], {
    cwd: root,
    encoding: "utf8",
    input: `SET NOCOUNT ON;\n${query}\n`,
  });
  if (result.status !== 0) {
    throw new Error(result.stdout + result.stderr);
  }
  return result.stdout.trim();
}

const dropDatabase = `IF DB_ID('VilcoLoad') IS NOT NULL
BEGIN ALTER DATABASE VilcoLoad SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE VilcoLoad; END`;

/** Data of other customers, so that a missing index shows. */
const seed = `
DECLARE @user uniqueidentifier = (SELECT TOP 1 Id FROM Users);
INSERT Organizations (Id, Name, CreatedByUserId, CreatedAtUtc, UpdatedAtUtc)
SELECT NEWID(), CONCAT('Organization ', value), @user, SYSUTCDATETIME(), SYSUTCDATETIME() FROM GENERATE_SERIES(1, 5000);
INSERT Projects (Id, OrganizationId, CreatedByUserId, Name, Description, Status, GenerationScope, CreatedAtUtc, UpdatedAtUtc)
SELECT NEWID(), o.Id, @user, CONCAT('Project ', s.value), '', 'Draft', 'Fullstack', SYSUTCDATETIME(), SYSUTCDATETIME()
FROM Organizations o CROSS JOIN GENERATE_SERIES(1, 10) s;
INSERT AuditEvents (Id, OrganizationId, ProjectId, Action, ResourceType, ResourceId, CorrelationId, OccurredAtUtc)
SELECT NEWID(), p.OrganizationId, p.Id, 'project.updated', 'project', p.Id, 'seed', DATEADD(minute, -s.value, SYSUTCDATETIME())
FROM Projects p CROSS JOIN GENERATE_SERIES(1, 10) s;
INSERT UsageRecords (Id, OrganizationId, ProjectId, SubjectId, Operation, Quantity, EstimatedCostUsd, OccurredAtUtc)
SELECT NEWID(), p.OrganizationId, p.Id, NEWID(), 'generation', 1, 0, SYSUTCDATETIME()
FROM Projects p CROSS JOIN GENERATE_SERIES(1, 5) s;
INSERT PlatformJobs (Id, ProjectId, Type, SubjectId, IdempotencyKey, Status, AttemptCount, MaxAttempts, CorrelationId,
  AvailableAtUtc, CreatedAtUtc, CompletedAtUtc)
SELECT NEWID(), p.Id, 'asset.verify', NEWID(), CONVERT(nvarchar(40), NEWID()), 'Succeeded', 1, 3, 'seed',
  SYSUTCDATETIME(), SYSUTCDATETIME(), SYSUTCDATETIME()
FROM Projects p CROSS JOIN GENERATE_SERIES(1, 4) s;`;

class Person {
  cookie = "";

  async call(name, method, path, body) {
    const isForm = body instanceof FormData;
    const started = performance.now();
    let response;
    let text = "";
    try {
      response = await fetch(origin + path, {
        method,
        headers: {
          "X-Vilco-Client": "load",
          Cookie: this.cookie,
          ...(body === undefined || isForm ? {} : { "Content-Type": "application/json" }),
        },
        body: body === undefined || isForm ? body : JSON.stringify(body),
      });
      text = await response.text();
    } catch (error) {
      errors.set(`${name}: ${error.message}`, (errors.get(`${name}: ${error.message}`) ?? 0) + 1);
      return undefined;
    }
    times.set(name, [...(times.get(name) ?? []), performance.now() - started]);
    if (!response.ok) {
      const key = `${name}: ${response.status} ${text.slice(0, 160)}`;
      errors.set(key, (errors.get(key) ?? 0) + 1);
      return undefined;
    }
    const session = response.headers.get("set-cookie");
    this.cookie = session?.split(";")[0] ?? this.cookie;
    return response.headers.get("content-type")?.includes("json") && text ? JSON.parse(text) : text;
  }

  async register(number) {
    this.password = "correct horse battery staple";
    const email = `load-${number}-${process.pid}@example.test`;
    await this.call("register", "POST", "/api/v1/auth/register", { email, password: this.password, displayName: "Load" });
    const [organization] = await this.call("list organizations", "GET", "/api/v1/organizations");
    this.organization = organization.id;
    await this.createProject();
    await this.upload(number);
  }

  async createProject() {
    const body = { organizationId: this.organization, name: "Load" };
    this.project = (await this.call("create project", "POST", "/api/v1/projects", body))?.id ?? this.project;
  }

  async upload(number) {
    const form = new FormData();
    form.append("file", new Blob([samplePng(390, 844, number)], { type: "image/png" }), `${number}.png`);
    await this.call("upload", "POST", `/api/v1/projects/${this.project}/design-assets`, form);
  }

  /** Mostly reading, sometimes writing, with a second to think. */
  async work(until, number) {
    for (let round = 1; performance.now() < until; round += 1) {
      const project = `/api/v1/projects/${this.project}`;
      await this.call("list projects", "GET", "/api/v1/projects?pageSize=12");
      await this.call("open project", "GET", project);
      await Promise.all([
        this.call("activity", "GET", `${project}/activity?pageSize=10`),
        this.call("list designs", "GET", `${project}/design-assets?pageSize=100`),
        this.call("list generations", "GET", `${project}/generation-jobs?pageSize=5`),
      ]);
      await this.call("usage", "GET", `/api/v1/organizations/${this.organization}/usage`);
      if (round % 5 === number % 5) {
        await this.createProject();
        await this.upload(number * 1000 + round);
      }
      await new Promise((resolve) => setTimeout(resolve, 500 + Math.random() * 1000));
    }
  }
}

async function waitFor(isDone, limit) {
  const started = performance.now();
  while (performance.now() - started < limit * 1000) {
    if (await isDone()) {
      return (performance.now() - started) / 1000;
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`Waited ${limit} seconds in vain.`);
}

function report(duration) {
  const percentile = (sorted, share) => sorted[Math.min(sorted.length - 1, Math.floor(sorted.length * share))];
  let isFast = true;
  let total = 0;
  console.log("\noperation              calls    p50 ms    p95 ms    p99 ms");
  for (const [name, values] of [...times].sort()) {
    const sorted = values.sort((first, second) => first - second);
    const p95 = percentile(sorted, 0.95);
    // Registering hashes a password on purpose slowly, so it has no limit here.
    const limit = name === "register" || name === "delete account" ? Infinity : /create|upload/.test(name) ? limits.write : limits.read;
    isFast &&= p95 <= limit;
    total += sorted.length;
    const cells = [percentile(sorted, 0.5), p95, percentile(sorted, 0.99)].map((value) => value.toFixed(0).padStart(10));
    console.log(`${name.padEnd(20)}${String(sorted.length).padStart(8)}${cells.join("")}${p95 <= limit ? "" : "  TOO SLOW"}`);
  }
  console.log(`\n${total} requests, about ${(total / duration).toFixed(0)} per second`);
  for (const [message, count] of errors) {
    console.log(`ERROR ${count} x ${message}`);
  }
  return isFast && errors.size === 0;
}

const build = spawnSync("dotnet", ["build", "src/platform/Vilco.Api", "-c", "Release", "-v", "q"], { cwd: root, stdio: "inherit" });
if (build.status !== 0) {
  throw new Error("The build failed.");
}
sql(dropDatabase, "master");
const api = spawn("dotnet", ["bin/Release/net11.0/Vilco.Api.dll"], {
  cwd: `${root}src/platform/Vilco.Api`,
  stdio: ["ignore", "ignore", "inherit"],
  env: {
    ...process.env,
    ...settings,
    ASPNETCORE_ENVIRONMENT: "Development",
    ASPNETCORE_URLS: origin,
    ConnectionStrings__Vilco: settings.ConnectionStrings__Vilco.replace("Database=Vilco", "Database=VilcoLoad"),
    Storage__S3__Bucket: "vilco-load",
    Email__PickupDirectory: `${root}.local/load/mail`,
    Database__MigrateOnStartup: "true",
    RateLimits__AuthPerMinute: "100000",
    RateLimits__RequestsPerMinute: "1000000",
    Logging__LogLevel__Default: "Warning",
  },
});
let isGood = false;
try {
  await waitFor(async () => (await fetch(`${origin}/health/ready`).catch(() => undefined))?.ok, 90);
  const crowd = Array.from({ length: people }, () => new Person());
  await crowd[0].register(0);
  console.log("Filling the database...");
  sql(seed);
  console.log(sql("SELECT CONCAT((SELECT COUNT(*) FROM Projects), ' projects, ', (SELECT COUNT(*) FROM AuditEvents), ' audit entries, ', (SELECT COUNT(*) FROM PlatformJobs), ' jobs');"));
  await Promise.all(crowd.slice(1).map((person, index) => person.register(index + 1)));
  console.log(`${people} people for ${seconds} seconds...`);
  await Promise.all(crowd.map((person, index) => person.work(performance.now() + seconds * 1000, index)));
  isGood = report(seconds);

  const open = "SELECT COUNT(*) FROM PlatformJobs WHERE Status IN ('Queued', 'Running');";
  console.log(`Remaining background work done after ${(await waitFor(() => sql(open) === "0", 300)).toFixed(0)} s`);
  const failed = sql("SELECT COUNT(*) FROM PlatformJobs WHERE Status = 'Failed';");
  await Promise.all(crowd.map((person) => person.call("delete account", "POST", "/api/v1/auth/delete-account", { password: person.password })));
  const left = "SELECT COUNT(*) FROM Projects WHERE DeletedAtUtc IS NOT NULL AND PurgedAtUtc IS NULL;";
  console.log(`Everything these people stored is gone after ${(await waitFor(() => sql(left) === "0" && sql(open) === "0", 300)).toFixed(0)} s`);
  isGood &&= failed === "0" && errors.size === 0 && sql("SELECT COUNT(*) FROM DesignAssets;") === "0";
} finally {
  api.kill();
  await new Promise((resolve) => setTimeout(resolve, 2000));
  sql(dropDatabase, "master");
}
console.log(isGood ? "Passed." : "Not good enough. See above.");
process.exitCode = isGood ? 0 : 1;
