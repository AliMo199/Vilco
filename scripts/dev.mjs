// Starts everything for development. Default: LocalDB, local files, logged events and local Python services.
// With --services: SQL Server, MinIO, RabbitMQ and the Python services from compose.yaml.
import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { existsSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { loadEnv } from "./load-env.mjs";
import { startService } from "./python-services.mjs";

const root = fileURLToPath(new URL("..", import.meta.url));
const settings = existsSync(new URL("../.env", import.meta.url)) ? loadEnv() : {};
if (process.argv.includes("--services") && !settings.VILCO_SERVICE_KEY) {
  throw new Error("Run node scripts/init-env.mjs first.");
}
const children = [];
let apiEnv;

if (process.argv.includes("--services")) {
  apiEnv = { ...process.env, ...settings };
  // Runs outside Docker on purpose: it starts containers, and the Docker socket must never be mounted into one.
  children.push(startService("execution", 5096, { ...process.env, VILCO_SERVICE_KEY: settings.VILCO_SERVICE_KEY }));
} else {
  const key = randomBytes(24).toString("hex");
  const aiSettings = Object.fromEntries(Object.entries(settings).filter(([name]) => name.startsWith("VILCO_AI_")));
  apiEnv = { ...process.env, Services__Key: key };
  children.push(
    startService("design", 5091, { ...process.env, VILCO_SERVICE_KEY: key }),
    startService("ai", 5092, { ...process.env, ...aiSettings, VILCO_SERVICE_KEY: key }),
    startService("generation", 5095, { ...process.env, VILCO_SERVICE_KEY: key }),
    startService("execution", 5096, { ...process.env, VILCO_SERVICE_KEY: key }),
  );
}

children.push(
  spawn("dotnet", ["run", "--project", "src/platform/Vilco.Api", "--launch-profile", "http"], {
    cwd: root,
    env: apiEnv,
    stdio: "inherit",
  }),
  spawn(process.execPath, ["node_modules/vite/bin/vite.js"], {
    cwd: fileURLToPath(new URL("../apps/web", import.meta.url)),
    env: process.env,
    stdio: "inherit",
  }),
);

function stop() {
  for (const child of children) {
    child.kill();
  }
}

process.on("SIGINT", stop);
process.on("SIGTERM", stop);
for (const child of children) {
  child.on("exit", (code) => {
    stop();
    process.exitCode ||= code ?? 0;
  });
}
