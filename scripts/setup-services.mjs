// Creates services/.venv with the locked dependencies. Needs Python 3.13.
import { spawnSync } from "node:child_process";
import { existsSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { pythonPath } from "./python-services.mjs";

const cwd = fileURLToPath(new URL("../services", import.meta.url));

function run(command, args) {
  const { status } = spawnSync(command, args, { cwd, stdio: "inherit" });
  if (status !== 0) {
    process.exit(status ?? 1);
  }
}

if (!existsSync(pythonPath)) {
  run(process.env.PYTHON ?? (process.platform === "win32" ? "python" : "python3"), ["-m", "venv", ".venv"]);
}
run(pythonPath, ["-m", "pip", "install", "--quiet", "--disable-pip-version-check", "uv"]);
run(pythonPath, ["-m", "uv", "sync", "--frozen"]);

// Generated projects are only ever built inside this image. Everything else works without it.
const docker = spawnSync("docker", ["info"], { stdio: "ignore" });
if (docker.status === 0) {
  run(pythonPath, ["-m", "vilco_services.execution.image"]);
} else {
  console.warn("Docker is not running, so the sandbox image was not built. Run this script again before you generate a project.");
}
