// Locates the Python environment and starts the two services from it.
import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { fileURLToPath } from "node:url";

const directory = fileURLToPath(new URL("../services/", import.meta.url));
export const pythonPath = `${directory}.venv/${process.platform === "win32" ? "Scripts/python.exe" : "bin/python"}`;

export function startService(name, port, env) {
  if (!existsSync(pythonPath)) {
    throw new Error("The Python environment is missing. Run: node scripts/setup-services.mjs");
  }
  // name is design, ai, generation or execution.
  const factory = `vilco_services.${name}.app:create`;
  return spawn(pythonPath, ["-m", "uvicorn", "--factory", factory, "--host", "127.0.0.1", "--port", String(port)], {
    cwd: directory,
    env,
    stdio: "inherit",
  });
}
