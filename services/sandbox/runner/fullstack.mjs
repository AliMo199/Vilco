// Builds a backend, with or without a web application, against a real SQL Server in the same container.
import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { readdir, readFile, rename, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { baseUrl, checkWeb, describe, finish, linkPackages, openBrowser, project, readRequest, run, serve, visitPages, writeProject } from "./common.mjs";

const apiPort = 5080;
const web = join(project, "web");
const backend = join(project, "backend");
const migrations = join(backend, "src/App.Infrastructure/Migrations");
// Created here and gone with the container.
const password = `Aa1${randomBytes(18).toString("hex")}`;
const connection = (database) =>
  `Server=127.0.0.1;Database=${database};User ID=sa;Password=${password};TrustServerCertificate=true;Encrypt=false`;
const dotnetEnv = {
  DOTNET_CLI_HOME: "/tmp/dotnet",
  DOTNET_NOLOGO: "1",
  DOTNET_CLI_TELEMETRY_OPTOUT: "1",
  DOTNET_GENERATE_ASPNET_CERTIFICATE: "false",
  MSBUILDDISABLENODEREUSE: "1",
  NUGET_PACKAGES: "/opt/nuget",
  // The vulnerability list comes from the internet, which is not reachable here.
  NuGetAudit: "false",
};

function dotnet(name, args, seconds, env = {}) {
  return run({ name, command: "dotnet", args, cwd: backend, env: { ...dotnetEnv, ...env }, seconds });
}

/** Runs steps in order and reports them as one check that stops at the first failure. */
async function sequence(name, steps) {
  const started = Date.now();
  let result;
  for (const step of steps) {
    result = await step();
    if (result.status !== "passed") {
      break;
    }
  }
  return { ...result, name, durationMs: Date.now() - started };
}

function startDatabase() {
  spawn("/opt/mssql/bin/sqlservr", {
    env: {
      PATH: process.env.PATH,
      HOME: "/tmp",
      ACCEPT_EULA: "Y",
      MSSQL_PID: "Express",
      MSSQL_SA_PASSWORD: password,
      MSSQL_MEMORY_LIMIT_MB: "1536",
      MSSQL_IP_ADDRESS: "127.0.0.1",
    },
    stdio: "ignore",
  });
}

async function waitForDatabase() {
  for (let attempt = 0; attempt < 60; attempt += 1) {
    const { status } = await run({
      name: "database",
      command: "/opt/mssql-tools18/bin/sqlcmd",
      args: ["-C", "-S", "127.0.0.1", "-U", "sa", "-P", password, "-l", "2", "-Q", "SELECT 1"],
      cwd: "/tmp",
      seconds: 10,
    });
    if (status === "passed") {
      return true;
    }
    await sleep(1000);
  }
  return false;
}

/** The tool names migrations after the current time. A fixed name keeps repeated generations identical. */
async function fixMigrationNames() {
  for (const file of await readdir(migrations)) {
    const stamp = /^(\d{14})_Initial/.exec(file)?.[1];
    if (stamp !== undefined) {
      const content = await readFile(join(migrations, file), "utf8");
      await writeFile(join(migrations, file), content.replaceAll(stamp, "20260101000000"));
      await rename(join(migrations, file), join(migrations, file.replace(stamp, "20260101000000")));
    }
  }
  return { status: "passed", log: "" };
}

function ef(...args) {
  return run({
    name: "ef",
    command: "/opt/tools/dotnet-ef",
    args: ["migrations", ...args, "--no-build", "-p", "src/App.Infrastructure", "-s", "src/App.Infrastructure"],
    cwd: backend,
    env: dotnetEnv,
    seconds: 60,
  });
}

const build = () => dotnet("build", ["build", "App.slnx", "--no-restore"], 150);

async function checkBackend() {
  const checks = [
    await sequence("backend_build", [() => dotnet("restore", ["restore", "App.slnx", "--locked-mode"], 90), build]),
  ];
  const skip = (names) => names.map((name) => describe(name, "not_run", ["The backend build failed."]));
  if (checks[0].status !== "passed") {
    return [...checks, ...skip(["migrations", "backend_format", "backend_test"])];
  }
  checks.push(
    await sequence("migrations", [
      () => ef("add", "Initial", "-o", "Migrations"),
      fixMigrationNames,
      build,
      () => ef("has-pending-model-changes"),
    ]),
  );
  checks.push(await dotnet("backend_format", ["format", "App.slnx", "--no-restore", "--verify-no-changes"], 90));
  checks.push(
    (await waitForDatabase())
      ? // Loaded by dotnet, because nothing in the work folder may be started as a program.
        await dotnet("backend_test", ["tests/App.Tests/bin/Debug/net11.0/App.Tests.dll"], 150, { TEST_SQL: connection("{0}") })
      : describe("backend_test", "failed", ["SQL Server did not start."]),
  );
  return checks;
}

async function startApi() {
  let log = "";
  const child = spawn("dotnet", ["bin/Debug/net11.0/App.Api.dll"], {
    cwd: join(backend, "src/App.Api"),
    env: {
      PATH: process.env.PATH,
      ...dotnetEnv,
      HOME: "/tmp",
      ASPNETCORE_ENVIRONMENT: "Development",
      ASPNETCORE_URLS: `http://127.0.0.1:${apiPort}`,
      ConnectionStrings__App: connection("App"),
      RateLimits__AccountPerMinute: "1000",
    },
    stdio: ["ignore", "pipe", "pipe"],
  });
  for (const stream of [child.stdout, child.stderr]) {
    stream.on("data", (data) => {
      log = (log + data).slice(-10_000);
    });
  }
  for (let attempt = 0; attempt < 60; attempt += 1) {
    const isReady = await fetch(`http://127.0.0.1:${apiPort}/health`).then((response) => response.ok, () => false);
    if (isReady) {
      return () => log;
    }
    await sleep(500);
  }
  throw new Error(`The backend did not start.\n${log}`);
}

const samples = {
  string: "Sample 4711",
  text: "Sample text 4711",
  email: "sample4711@example.test",
  url: "https://example.test/4711",
  integer: "4711",
  decimal: "47.11",
  date: "2026-01-31",
  datetime: "2026-01-31T10:30",
};

function expect(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

async function submit(page) {
  await page.locator('button[type="submit"]').first().click();
}

/** Uses the real pages for registering and signing in, not only the API behind them. */
async function useAccounts(context, { signIn, registerPage, isBuiltInRegister }) {
  const account = { email: "person@example.test", password: "correct horse battery staple" };
  const page = await context.newPage();
  const status = () => page.evaluate(() => fetch("/api/account/me").then((response) => response.status));
  const send = async (path, needsSwitch) => {
    await page.goto(`${baseUrl}${path}`, { waitUntil: "load" });
    if (needsSwitch) {
      await page.getByRole("button", { name: "Create an account" }).click();
    }
    await page.locator('input[name="email"]').fill(account.email);
    await page.locator('input[name="password"]').fill(account.password);
    const answered = page.waitForResponse((response) => response.url().includes("/api/account/") && response.request().method() === "POST");
    await submit(page);
    const response = await answered;
    expect(response.ok(), `${path} answered with status ${response.status()}.`);
  };
  await send(registerPage, isBuiltInRegister);
  expect((await status()) === 200, "Registering did not sign the person in.");
  await page.evaluate(() => fetch("/api/account/logout", { method: "POST", headers: { "X-App-Client": "test" } }));
  expect((await status()) === 401, "Signing out did not work.");
  await send(signIn, false);
  expect((await status()) === 200, "Signing in did not work.");
  await page.close();
}

async function fillForm(context, { page: path, entity, fields, listPath }) {
  const page = await context.newPage();
  await page.goto(`${baseUrl}${path}`, { waitUntil: "load" });
  for (const { name, type } of fields) {
    const control = page.locator(`[name="${name}"]`).first();
    if (type === "boolean") {
      await control.check();
    } else if ((await control.evaluate((element) => element.tagName)) !== "SELECT") {
      await control.fill(samples[type]);
    }
  }
  await submit(page);
  await page.getByText("Saved.", { exact: true }).waitFor({ timeout: 10_000 });
  if (listPath !== null) {
    const list = await page.evaluate((url) => fetch(url).then((response) => response.text()), listPath);
    expect(list.includes("4711") || fields.every(({ type }) => ["boolean", "date", "datetime"].includes(type)), `The saved ${entity} is not in the list.`);
    expect(JSON.parse(list).totalCount === 1, `There should be exactly one saved ${entity}.`);
  }
  await page.close();
  return `${path}: saved one ${entity} through the page`;
}

async function readArtifacts() {
  const artifacts = [];
  for (const file of await readdir(migrations)) {
    artifacts.push({ path: `backend/src/App.Infrastructure/Migrations/${file}`, content: await readFile(join(migrations, file), "utf8") });
  }
  const response = await fetch(`http://127.0.0.1:${apiPort}/openapi/v1.json`);
  expect(response.ok, "The API description could not be read.");
  const description = await response.json();
  // It would name the address inside this container.
  delete description.servers;
  artifacts.push({ path: "backend/openapi.json", content: `${JSON.stringify(description, null, 2)}\n` });
  return artifacts;
}

const { files, pages, flows, accounts } = await readRequest();
await writeProject(files);
startDatabase();
const hasWeb = pages.length > 0;
if (hasWeb) {
  await linkPackages(web);
}
const webChecks = hasWeb ? await checkWeb(web) : [];
const backendChecks = await checkBackend();
const checks = [...webChecks, ...backendChecks];
if (checks.some(({ status }) => status !== "passed")) {
  const names = hasWeb ? ["pages", "accessibility", "integration"] : ["integration"];
  await finish({ checks: [...checks, ...names.map((name) => describe(name, "not_run", ["An earlier check failed."]))] });
}

const started = Date.now();
const notes = [];
let captures = [];
let artifacts = [];
let readLog = () => "";
try {
  readLog = await startApi();
  artifacts = await readArtifacts();
  notes.push("The backend started and created its tables in an empty database.");
  if (hasWeb) {
    await serve(join(web, "dist"), apiPort);
    const { browser, context } = await openBrowser();
    if (accounts !== null) {
      await useAccounts(context, accounts);
      notes.push("Registering, signing out and signing in work through the pages.");
    }
    const visited = await visitPages(context, pages);
    captures = visited.captures;
    checks.push(...visited.checks);
    for (const flow of flows) {
      notes.push(await fillForm(context, flow));
    }
    await browser.close();
  }
  checks.push(describe("integration", "passed", notes, Date.now() - started));
} catch (error) {
  if (hasWeb && !checks.some(({ name }) => name === "pages")) {
    checks.push(...["pages", "accessibility"].map((name) => describe(name, "not_run", ["An earlier step failed."])));
  }
  checks.push(describe("integration", "failed", [...notes, String(error?.message ?? error), readLog()], Date.now() - started));
}
await finish({ checks, captures, artifacts });
