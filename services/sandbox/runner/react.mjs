import { join } from "node:path";
import { checkWeb, describe, finish, linkPackages, openBrowser, project, readRequest, serve, visitPages, writeProject } from "./common.mjs";

const { files, pages } = await readRequest();
await writeProject(files);
await linkPackages(project);
const checks = await checkWeb(project);
if (checks.at(-1).status !== "passed") {
  const skipped = ["The build failed."];
  await finish({ checks: [...checks, describe("pages", "not_run", skipped), describe("accessibility", "not_run", skipped)] });
}
await serve(join(project, "dist"));
const { browser, context } = await openBrowser();
const visited = await visitPages(context, pages);
await browser.close();
await finish({ checks: [...checks, ...visited.checks], captures: visited.captures });
