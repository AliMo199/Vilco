// Creates .env from .env.example with random local credentials. On later runs it only adds settings
// that are missing, and never changes existing values.
import { randomBytes } from "node:crypto";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const envPath = fileURLToPath(new URL("../.env", import.meta.url));
const examplePath = fileURLToPath(new URL("../.env.example", import.meta.url));
const settingName = /^([A-Za-z_][A-Za-z0-9_]*)=/;

const example = readFileSync(examplePath, "utf8").replaceAll(
  /=CHANGE_ME$/gm,
  // The prefix satisfies SQL Server's complexity rule.
  () => `=Vk1${randomBytes(24).toString("hex")}`,
);

if (!existsSync(envPath)) {
  writeFileSync(envPath, example, { mode: 0o600 });
  console.log("Created .env with random local credentials.");
} else {
  const current = readFileSync(envPath, "utf8");
  const existing = new Set(current.split(/\r?\n/).map((line) => settingName.exec(line)?.[1]));
  const missing = example.split("\n").filter((line) => {
    const name = settingName.exec(line)?.[1];
    return name !== undefined && !existing.has(name);
  });
  if (missing.length > 0) {
    writeFileSync(envPath, `${current.trimEnd()}\n${missing.join("\n")}\n`);
  }
  console.log(`.env already exists. Added ${missing.length} missing settings.`);
}
