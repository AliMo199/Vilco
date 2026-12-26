// Runs inside the sandbox. Reads a project as JSON from stdin, checks it with fixed commands, and writes one
// JSON result to stdout. The code under test can interfere with this process, so callers must treat the
// result as untrusted.
import { spawn } from "node:child_process";
import { createReadStream } from "node:fs";
import { mkdir, readFile, readdir, stat, symlink, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { dirname, extname, join, normalize, sep } from "node:path";
import { chromium } from "playwright";

const project = "/work/app";
const installed = "/opt/app/node_modules";
const maxLogLength = 20_000;
const maxPageHeight = 6000;

// The only commands that ever run. Requests cannot add to them.
const commands = [
  { name: "typecheck", args: ["typescript/bin/tsc", "--noEmit"], seconds: 90 },
  { name: "lint", args: ["eslint/bin/eslint.js", ".", "--max-warnings", "0"], seconds: 90 },
  { name: "test", args: ["vitest/vitest.mjs", "run"], seconds: 90 },
  { name: "build", args: ["vite/bin/vite.js", "build"], seconds: 90 },
];

async function readRequest() {
  const chunks = [];
  for await (const chunk of process.stdin) {
    chunks.push(chunk);
  }
  return JSON.parse(Buffer.concat(chunks).toString("utf8"));
}

async function writeProject(files) {
  for (const { path, content } of files) {
    const target = normalize(join(project, path));
    if (!target.startsWith(project + sep)) {
      throw new Error(`Unsafe path: ${path}`);
    }
    await mkdir(dirname(target), { recursive: true });
    await writeFile(target, content);
  }
  // Links to the read-only packages inside a writable folder, because tools keep caches there.
  await mkdir(join(project, "node_modules"));
  for (const name of await readdir(installed)) {
    await symlink(join(installed, name), join(project, "node_modules", name));
  }
}

function run({ name, args, seconds }) {
  return new Promise((resolve) => {
    const started = Date.now();
    let log = "";
    const child = spawn(process.execPath, [join(installed, args[0]), ...args.slice(1)], {
      cwd: project,
      env: { PATH: process.env.PATH, HOME: "/tmp", CI: "1", NO_COLOR: "1" },
      stdio: ["ignore", "pipe", "pipe"],
      timeout: seconds * 1000,
      killSignal: "SIGKILL",
    });
    const collect = (data) => {
      log = (log + data.toString("utf8")).slice(-maxLogLength);
    };
    child.stdout.on("data", collect);
    child.stderr.on("data", collect);
    child.on("error", (error) => collect(Buffer.from(error.message)));
    child.on("close", (code, signal) => {
      if (signal !== null) {
        log += `\nStopped after ${seconds} seconds.`;
      }
      resolve({ name, status: code === 0 ? "passed" : "failed", durationMs: Date.now() - started, log });
    });
  });
}

const contentTypes = { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml" };

async function serve() {
  const root = join(project, "dist");
  const server = createServer(async (request, response) => {
    const path = normalize(join(root, decodeURIComponent(new URL(request.url, "http://localhost").pathname)));
    const isFile = path.startsWith(root + sep) && (await stat(path).then((info) => info.isFile(), () => false));
    const file = isFile ? path : join(root, "index.html");
    response.setHeader("Content-Type", contentTypes[extname(file)] ?? "application/octet-stream");
    createReadStream(file).pipe(response);
  });
  await new Promise((resolve) => server.listen(4173, "127.0.0.1", resolve));
  return server;
}

async function visitPages(pages) {
  const started = Date.now();
  const server = await serve();
  // The container is the security boundary. Chromium's own sandbox needs privileges that it does not have.
  const browser = await chromium.launch({ args: ["--no-sandbox", "--disable-dev-shm-usage"] });
  const axe = await readFile(createRequire(import.meta.url).resolve("axe-core/axe.min.js"), "utf8");
  const captures = [];
  const problems = [];
  const accessibility = [];
  try {
    for (const { screenId, path, width, height } of pages) {
      const page = await browser.newPage({ viewport: { width, height }, reducedMotion: "reduce" });
      page.on("pageerror", (error) => problems.push(`${path}: ${error.message}`));
      page.on("console", (message) => {
        if (message.type() === "error") {
          problems.push(`${path}: ${message.text()}`);
        }
      });
      await page.goto(`http://127.0.0.1:4173${path}`, { waitUntil: "load", timeout: 20_000 });
      await page.waitForSelector("main", { timeout: 10_000 });
      const fullHeight = await page.evaluate(() => document.documentElement.scrollHeight);
      const clip = { x: 0, y: 0, width, height: Math.min(Math.max(fullHeight, height), maxPageHeight) };
      const image = await page.screenshot({ fullPage: true, clip });
      captures.push({ screenId, png: image.toString("base64") });
      await page.evaluate(axe);
      const { violations } = await page.evaluate(() =>
        globalThis.axe.run({ runOnly: ["wcag2a", "wcag2aa", "wcag21aa", "wcag22aa"] }),
      );
      accessibility.push(...violations.map(({ id, help, nodes }) => `${path}: ${help} (${id}, ${nodes.length} places)`));
      await page.close();
    }
  } catch (error) {
    problems.push(error instanceof Error ? error.message : String(error));
  } finally {
    await browser.close();
    server.close();
  }
  const durationMs = Date.now() - started;
  return {
    captures,
    checks: [
      { name: "pages", status: problems.length === 0 ? "passed" : "failed", durationMs, log: problems.join("\n").slice(0, maxLogLength) },
      {
        name: "accessibility",
        status: accessibility.length === 0 ? "passed" : "warning",
        durationMs: 0,
        log: accessibility.join("\n").slice(0, maxLogLength),
      },
    ],
  };
}

const { files, pages } = await readRequest();
await writeProject(files);
const checks = [];
for (const command of commands) {
  checks.push(await run(command));
}

let captures = [];
if (checks.at(-1).status === "passed") {
  const visited = await visitPages(pages);
  captures = visited.captures;
  checks.push(...visited.checks);
} else {
  const skipped = { status: "not_run", durationMs: 0, log: "The build failed." };
  checks.push({ name: "pages", ...skipped }, { name: "accessibility", ...skipped });
}
await new Promise((resolve) => process.stdout.write(JSON.stringify({ checks, captures }), resolve));
process.exit(0);
