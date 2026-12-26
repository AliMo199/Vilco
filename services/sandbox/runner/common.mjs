// Shared by the runners inside the sandbox images. Each reads a project as JSON from stdin, checks it with fixed
// commands, and writes one JSON result to stdout. The code under test can interfere with this process, so callers
// must treat the result as untrusted.
import { spawn } from "node:child_process";
import { createReadStream } from "node:fs";
import { mkdir, readFile, readdir, stat, symlink, writeFile } from "node:fs/promises";
import { createServer, request as forward } from "node:http";
import { createRequire } from "node:module";
import { dirname, extname, join, normalize, sep } from "node:path";
import { chromium } from "playwright";

export const project = "/work/app";
const installed = "/opt/app/node_modules";
const maxLogLength = 20_000;
const maxPageHeight = 6000;

export async function readRequest() {
  const chunks = [];
  for await (const chunk of process.stdin) {
    chunks.push(chunk);
  }
  return JSON.parse(Buffer.concat(chunks).toString("utf8"));
}

export async function writeProject(files) {
  for (const { path, content } of files) {
    const target = normalize(join(project, path));
    if (!target.startsWith(project + sep)) {
      throw new Error(`Unsafe path: ${path}`);
    }
    await mkdir(dirname(target), { recursive: true });
    await writeFile(target, content);
  }
}

// Links to the read-only packages inside a writable folder, because tools keep caches there.
export async function linkPackages(directory) {
  await mkdir(join(directory, "node_modules"));
  for (const name of await readdir(installed)) {
    await symlink(join(installed, name), join(directory, "node_modules", name));
  }
}

export function run({ name, command = process.execPath, args, cwd, env = {}, seconds }) {
  return new Promise((resolve) => {
    const started = Date.now();
    let log = "";
    const child = spawn(command, args, {
      cwd,
      env: { PATH: process.env.PATH, HOME: "/tmp", CI: "1", NO_COLOR: "1", ...env },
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

export async function checkWeb(directory) {
  const commands = [
    { name: "typecheck", args: ["typescript/bin/tsc", "--noEmit"] },
    { name: "lint", args: ["eslint/bin/eslint.js", ".", "--max-warnings", "0"] },
    { name: "test", args: ["vitest/vitest.mjs", "run"] },
    { name: "build", args: ["vite/bin/vite.js", "build"] },
  ];
  const checks = [];
  for (const { name, args } of commands) {
    checks.push(await run({ name, args: [join(installed, args[0]), ...args.slice(1)], cwd: directory, seconds: 90 }));
  }
  return checks;
}

const contentTypes = { ".html": "text/html", ".js": "text/javascript", ".css": "text/css", ".svg": "image/svg+xml" };

export async function serve(root, apiPort) {
  const server = createServer(async (request, response) => {
    if (apiPort !== undefined && request.url.startsWith("/api/")) {
      const { method, headers, url } = request;
      const upstream = forward({ host: "127.0.0.1", port: apiPort, method, path: url, headers }, (answer) => {
        response.writeHead(answer.statusCode, answer.headers);
        answer.pipe(response);
      });
      upstream.on("error", () => {
        response.statusCode = 502;
        response.end();
      });
      request.pipe(upstream);
      return;
    }
    const path = normalize(join(root, decodeURIComponent(new URL(request.url, "http://localhost").pathname)));
    const isFile = path.startsWith(root + sep) && (await stat(path).then((info) => info.isFile(), () => false));
    const file = isFile ? path : join(root, "index.html");
    response.setHeader("Content-Type", contentTypes[extname(file)] ?? "application/octet-stream");
    createReadStream(file).pipe(response);
  });
  await new Promise((resolve) => server.listen(4173, "127.0.0.1", resolve));
  return server;
}

export const baseUrl = "http://127.0.0.1:4173";

export async function openBrowser() {
  // The container is the security boundary. Chromium's own sandbox needs privileges that it does not have.
  const browser = await chromium.launch({ args: ["--no-sandbox", "--disable-dev-shm-usage"] });
  return { browser, context: await browser.newContext({ reducedMotion: "reduce" }) };
}

export async function visitPages(context, pages) {
  const started = Date.now();
  const axe = await readFile(createRequire(import.meta.url).resolve("axe-core/axe.min.js"), "utf8");
  const captures = [];
  const problems = [];
  const accessibility = [];
  try {
    for (const { screenId, path, width, height } of pages) {
      const page = await context.newPage();
      await page.setViewportSize({ width, height });
      page.on("pageerror", (error) => problems.push(`${path}: ${error.message}`));
      page.on("console", (message) => {
        if (message.type() === "error") {
          problems.push(`${path}: ${message.text()}`);
        }
      });
      await page.goto(`${baseUrl}${path}`, { waitUntil: "networkidle", timeout: 20_000 });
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
  }
  return {
    captures,
    checks: [
      describe("pages", problems.length === 0 ? "passed" : "failed", problems, Date.now() - started),
      describe("accessibility", accessibility.length === 0 ? "passed" : "warning", accessibility, 0),
    ],
  };
}

export function describe(name, status, lines, durationMs = 0) {
  return { name, status, durationMs, log: lines.join("\n").slice(0, maxLogLength) };
}

export async function finish(result) {
  await new Promise((resolve) => process.stdout.write(JSON.stringify({ artifacts: [], captures: [], ...result }), resolve));
  process.exit(0);
}
