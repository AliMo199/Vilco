// Creates .env from .env.example with random local credentials. Never overwrites an existing file.
import { randomBytes } from "node:crypto";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

const envPath = fileURLToPath(new URL("../.env", import.meta.url));
const examplePath = fileURLToPath(new URL("../.env.example", import.meta.url));

if (existsSync(envPath)) {
  console.log(".env already exists; leaving it unchanged.");
} else {
  const content = readFileSync(examplePath, "utf8").replaceAll(
    /=CHANGE_ME$/gm,
    // The prefix satisfies SQL Server's complexity rule.
    () => `=Vk1${randomBytes(24).toString("hex")}`,
  );
  writeFileSync(envPath, content, { mode: 0o600 });
  console.log("Created .env with random local credentials.");
}
