// Starts the API and web app. Default: LocalDB, local files and logged events (no Docker).
// With --services: SQL Server, MinIO and RabbitMQ from compose.yaml.
import { spawn } from "node:child_process";
import { fileURLToPath } from "node:url";
import { loadEnv } from "./load-env.mjs";

const root = fileURLToPath(new URL("..", import.meta.url));
const env = process.argv.includes("--services") ? { ...process.env, ...loadEnv() } : process.env;

const children = [
  spawn("dotnet", ["run", "--project", "src/platform/Vilco.Api", "--launch-profile", "http"], {
    cwd: root,
    env,
    stdio: "inherit",
  }),
  spawn(process.execPath, ["node_modules/vite/bin/vite.js"], {
    cwd: fileURLToPath(new URL("../apps/web", import.meta.url)),
    env: process.env,
    stdio: "inherit",
  }),
];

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
