// Reads .env and expands ${NAME} references, as Docker Compose does.
import { readFileSync } from "node:fs";

export function loadEnv() {
  const path = new URL("../.env", import.meta.url);
  const values = {};
  for (const line of readFileSync(path, "utf8").split(/\r?\n/)) {
    const match = /^([A-Za-z_][A-Za-z0-9_]*)=(.*)$/.exec(line);
    if (match) {
      values[match[1]] = match[2].replaceAll(/\$\{(\w+)\}/g, (_, name) => values[name] ?? "");
    }
  }
  return values;
}
