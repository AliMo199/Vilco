// Checks an existing npm project with its own scripts. The packages arrive with the project, because there is no network.
// npm gets them from a small registry inside this container.
import { createReadStream, createWriteStream } from "node:fs";
import { mkdir, readFile, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { dirname, join, normalize, sep } from "node:path";
import { finish, project, run } from "./common.mjs";

const registry = "/work/registry";
const registryPort = 4873;
const npm = "/usr/local/lib/node_modules/npm/bin/npm-cli.js";

// The names that projects use for the same thing.
const scripts = [
  ["typecheck", ["typecheck", "type-check", "check-types", "types", "tsc"]],
  ["lint", ["lint"]],
  ["test", ["test"]],
  ["build", ["build"]],
];

/** Reads the JSON and leaves the rest of the stream for the packages. */
async function readInput() {
  const stream = process.stdin;
  const take = async (size) => {
    const parts = [];
    let left = size;
    while (left > 0) {
      const part = stream.read(Math.min(left, 65_536)) ?? (stream.readableLength > 0 ? stream.read() : null);
      if (part === null) {
        if (stream.readableEnded) {
          throw new Error("The input ended early.");
        }
        await new Promise((resolve) => {
          stream.once("readable", resolve);
          stream.once("end", resolve);
        });
        continue;
      }
      if (part.length > left) {
        stream.unshift(part.subarray(left));
      }
      parts.push(part.subarray(0, left));
      left -= Math.min(part.length, left);
    }
    return Buffer.concat(parts);
  };
  const request = JSON.parse((await take((await take(4)).readUInt32BE())).toString("utf8"));
  await mkdir(registry);
  for (const [index, { size }] of request.packages.entries()) {
    const file = createWriteStream(join(registry, String(index)));
    for (let left = size; left > 0; ) {
      const part = await take(Math.min(left, 1024 * 1024));
      left -= part.length;
      if (!file.write(part)) {
        await new Promise((resolve) => file.once("drain", resolve));
      }
    }
    await new Promise((resolve) => file.end(resolve));
  }
  return request;
}

function serveRegistry(packages) {
  const files = new Map(packages.map(({ path }, index) => [path, join(registry, String(index))]));
  const server = createServer((request, response) => {
    const file = files.get(request.url);
    if (file === undefined) {
      response.statusCode = 404;
      response.end();
      return;
    }
    createReadStream(file).pipe(response);
  });
  return new Promise((resolve) => server.listen(registryPort, "127.0.0.1", resolve));
}

async function writeFiles(files) {
  for (const { path, content, isBase64 } of files) {
    const target = normalize(join(project, path));
    if (!target.startsWith(project + sep)) {
      throw new Error(`Unsafe path: ${path}`);
    }
    await mkdir(dirname(target), { recursive: true });
    await writeFile(target, isBase64 ? Buffer.from(content, "base64") : content);
  }
}

const { files, directories, packages } = await readInput();
await writeFiles(files);
await serveRegistry(packages);

const checks = [];
for (const directory of directories) {
  const cwd = join(project, directory);
  const install = await run({
    name: "install",
    args: [
      npm, "ci", "--ignore-scripts", "--no-audit", "--no-fund", "--cache=/work/npm-cache",
      `--registry=http://127.0.0.1:${registryPort}/`,
    ],
    cwd,
    seconds: 240,
  });
  await rm("/work/npm-cache", { recursive: true, force: true });
  checks.push({ directory, ...install });
  const available = JSON.parse(await readFile(join(cwd, "package.json"), "utf8")).scripts ?? {};
  for (const [name, candidates] of scripts) {
    const script = candidates.find((candidate) => typeof available[candidate] === "string");
    // What npm init writes when there are no tests.
    if (script === undefined || available[script].includes("no test specified")) {
      continue;
    }
    if (install.status !== "passed") {
      checks.push({ directory, name, status: "not_run", durationMs: 0, log: "The packages could not be installed." });
      continue;
    }
    checks.push({ directory, ...(await run({ name, args: [npm, "run", script], cwd, seconds: 180 })) });
  }
}
await finish({ checks });
