// Starts the production containers with throwaway databases, checks them from outside, and removes everything again.
import { spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { fileURLToPath } from "node:url";
import { samplePng } from "./sample-png.mjs";

const origin = "https://localhost:18443";
const password = `Vk1${randomBytes(16).toString("hex")}`;
const database = (login) =>
  `Server=sqlserver;Database=Vilco;User ID=${login};Password=${password};TrustServerCertificate=true`;
const environment = {
  ...process.env,
  CHECK_PASSWORD: password,
  VILCO_DOMAIN: "localhost",
  VILCO_TLS: "internal",
  VILCO_DATABASE: database("vilco_api"),
  VILCO_MIGRATION_DATABASE: database("sa"),
  VILCO_S3_URL: "http://minio:9000",
  VILCO_S3_BUCKET: "vilco",
  VILCO_S3_ACCESS_KEY: "check",
  VILCO_S3_SECRET_KEY: password,
  VILCO_RABBITMQ_URI: `amqp://check:${password}@rabbitmq:5672`,
  VILCO_SMTP_HOST: "mail.invalid",
  VILCO_SMTP_FROM: "Vilco <no-reply@example.test>",
  VILCO_SERVICE_KEY: randomBytes(24).toString("hex"),
  VILCO_EXECUTION_URL: "http://execution.invalid:5096",
};

function compose(args, options = {}) {
  return spawnSync(
    "docker",
    ["compose", "--env-file", "deploy/.env.example", "-f", "deploy/compose.yaml", "-f", "deploy/compose.check.yaml", ...args],
    { cwd: fileURLToPath(new URL("..", import.meta.url)), env: environment, encoding: "utf8", stdio: "inherit", ...options },
  );
}

// The test certificate is made up on the spot. This process talks to localhost only.
process.env.NODE_TLS_REJECT_UNAUTHORIZED = "0";
let cookie = "";
let failures = 0;

function check(name, isGood, detail = "") {
  failures += isGood ? 0 : 1;
  console.log(`${isGood ? "ok    " : "FAILED"} ${name}${isGood ? "" : `: ${detail}`}`);
}

async function send(method, path, body, headers = {}) {
  const isForm = body instanceof FormData;
  const response = await fetch(origin + path, {
    method,
    redirect: "manual",
    headers: {
      "X-Vilco-Client": "check",
      ...(cookie === "" ? {} : { Cookie: cookie }),
      ...(body === undefined || isForm ? {} : { "Content-Type": "application/json" }),
      ...headers,
    },
    body: body === undefined || isForm ? body : JSON.stringify(body),
  });
  const text = await response.text();
  const isJson = response.headers.get("content-type")?.includes("json");
  return { status: response.status, headers: response.headers, text, json: isJson && text ? JSON.parse(text) : undefined };
}

async function waitFor(action, seconds) {
  for (let second = 0; second < seconds; second += 1) {
    try {
      const result = await action();
      if (result) {
        return result;
      }
    } catch {
      // Not up yet.
    }
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  return undefined;
}

async function run() {
  const isUp = await waitFor(async () => (await send("GET", "/api/v1/auth/me")).status === 401, 90);
  check("API starts in production mode behind the web server", isUp, "no answer");
  if (!isUp) {
    return;
  }

  const page = await send("GET", "/projects/anything");
  check("web application is served for every path", page.status === 200 && page.text.includes('id="root"'), page.status);
  check("pages have a strict content policy", page.headers.get("content-security-policy")?.includes("script-src 'self'"));
  check("HTTPS is remembered", page.headers.get("strict-transport-security")?.includes("max-age=31536000"));
  check("health details stay inside", !(await send("GET", "/health/ready")).text.includes("Healthy"));
  check("API description stays inside", !(await send("GET", "/openapi/v1.json")).text.includes('"openapi"'));

  const email = `${randomBytes(8).toString("hex")}@example.test`;
  const account = { email, password: "correct horse battery staple", displayName: "Check" };
  const registered = await send("POST", "/api/v1/auth/register", account);
  const session = registered.headers.get("set-cookie") ?? "";
  check("registering works while the mail server is down", registered.status === 200, registered.text);
  check(
    "session cookie is locked to HTTPS and this host",
    session.startsWith("__Host-") && /; secure/i.test(session) && /; httponly/i.test(session) && /; samesite=strict/i.test(session),
    session.replace(/=[^;]+/, "=..."),
  );
  cookie = session.split(";")[0];

  const organization = (await send("GET", "/api/v1/organizations")).json[0].id;
  const project = (await send("POST", "/api/v1/projects", { organizationId: organization, name: "Check" })).json.id;
  const form = new FormData();
  form.append("file", new Blob([samplePng(800, 600)], { type: "image/png" }), "screen.png");
  const uploaded = await send("POST", `/api/v1/projects/${project}/design-assets`, form);
  check("upload is accepted", uploaded.status === 201, uploaded.text);
  const isReady = await waitFor(async () => {
    const assets = await send("GET", `/api/v1/projects/${project}/design-assets`);
    return assets.json.items[0]?.processingStatus === "Ready";
  }, 60);
  check("worker, storage and design processor work together", isReady);

  const reach = "import socket; socket.create_connection(('1.1.1.1', 443), 4)";
  for (const [service, isAllowed] of [["design-processor", false], ["generation-engine", false], ["ai-orchestrator", true]]) {
    const result = compose(["exec", "-T", service, "python", "-c", reach], { stdio: "pipe" });
    check(`${service} ${isAllowed ? "can" : "cannot"} reach the internet`, (result.status === 0) === isAllowed, result.stderr);
  }

  compose(["restart", "api"]);
  const survived = await waitFor(async () => {
    const { status } = await send("GET", "/api/v1/auth/me");
    return status === 200 || status === 401 ? status : undefined;
  }, 60);
  check("sessions survive a restart", survived === 200, survived);

  cookie = "";
  const statuses = [];
  for (let attempt = 0; attempt < 25; attempt += 1) {
    const login = { email: "nobody@example.test", password: "wrong password" };
    statuses.push((await send("POST", "/api/v1/auth/login", login, { "X-Forwarded-For": `198.51.100.${attempt}` })).status);
  }
  check("made-up addresses do not get around the sign-in limit", statuses.at(-1) === 429, statuses.join(" "));

  const logs = compose(["logs", "--no-color", "api"], { stdio: "pipe" }).stdout;
  check("failed mail is logged without the address or link", logs.includes("confirm-email") && !logs.includes(email) && !logs.includes("token="));
  check("log holds no password", !logs.includes(password));
}

/** The API gets a login that can read and write rows, but not change tables. */
function createLogins() {
  const query = `CREATE LOGIN vilco_api WITH PASSWORD = '${password}'; CREATE DATABASE Vilco;
GO
USE Vilco; CREATE USER vilco_api FOR LOGIN vilco_api;
ALTER ROLE db_datareader ADD MEMBER vilco_api; ALTER ROLE db_datawriter ADD MEMBER vilco_api;
GO
`;
  const command = '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -b -i /dev/stdin';
  return compose(["exec", "-T", "sqlserver", "bash", "-c", command], { input: query, stdio: "pipe" });
}

let started = compose(["up", "-d", "--build", "--wait", "sqlserver"]);
started = started.status === 0 ? createLogins() : started;
started = started.status === 0 ? compose(["up", "-d", "--build"]) : started;
try {
  if (started.status === 0) {
    await run();
  } else {
    failures += 1;
  }
  if (failures > 0) {
    compose(["ps", "-a"]);
    compose(["logs", "--no-color", "--tail", "60", "migrate", "api", "web"]);
  }
} finally {
  compose(["down", "--volumes", "--remove-orphans"], { stdio: "ignore" });
}
console.log(failures === 0 ? "The deployment works." : `${failures} checks failed.`);
process.exitCode = failures === 0 ? 0 : 1;
