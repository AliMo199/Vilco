import { expect, test } from "@playwright/test";
import { aiPort } from "../playwright.config";
import { expectAccessible, expectNoSidewaysScroll, register, zip } from "./helpers";

const code = zip({
  "greeter/package.json": '{\n  "name": "greeter",\n  "version": "1.0.0",\n  "type": "module",\n  "scripts": { "test": "node --test" }\n}\n',
  "greeter/package-lock.json":
    '{ "name": "greeter", "version": "1.0.0", "lockfileVersion": 3, "requires": true, "packages": { "": { "name": "greeter", "version": "1.0.0" } } }\n',
  "greeter/.env": "PASSWORD=not-for-models\n",
  "greeter/greet.js": 'export function greet(name) {\n  return "Hello";\n}\n',
  "greeter/greet.test.js":
    'import assert from "node:assert";\nimport test from "node:test";\nimport { greet } from "./greet.js";\n\ntest("greets", () => {\n  assert.match(greet(), /^Hello/);\n});\n',
});

test("existing code is changed, checked, reviewed and downloaded", async ({ page }, testInfo) => {
  test.setTimeout(300_000);
  await register(page, "Ada");
  await page.getByRole("link", { name: "New project" }).click();
  await page.getByLabel("Name", { exact: true }).fill("Greeter");
  await page.getByLabel("What do you start from?").selectOption({ label: "Existing code, to change it" });
  await expect(page.getByLabel("What should Vilco generate?")).toBeHidden();
  await page.getByRole("button", { name: "Create project" }).click();
  await page
    .getByLabel("Upload your code as a ZIP file")
    .setInputFiles({ name: "greeter.zip", mimeType: "application/zip", buffer: code });
  await expect(page.getByText("Ready for changes")).toBeVisible({ timeout: 120_000 });
  await expect(page.getByText("5 files · JavaScript 2")).toBeVisible();
  await expect(page.getByText("1 file is kept away from AI models")).toBeVisible();
  await expect(page.getByRole("listitem").filter({ hasText: "Tests" }).getByText("Passed")).toBeVisible();
  const projectUrl = page.url();

  await page.getByRole("link", { name: "Connect an AI model" }).click();
  await page.getByLabel("AI service").selectOption({ label: "Another service with OpenAI's interface" });
  await page.getByLabel("Address").fill(`http://localhost:${aiPort}/v1`);
  await page.getByLabel("Model").fill("small-vision");
  await page.getByRole("button", { name: "Save and test" }).click();
  await expect(page.getByText("Saved. The model answers and can read pictures.")).toBeVisible();
  await page.goto(projectUrl);
  await expectAccessible(page);
  await page.getByLabel("What should change?").fill("Greet people with their name when there is one.");
  await page.getByRole("button", { name: "Propose a change" }).click();

  // The first try breaks a test. The second one repairs it.
  await expect(page.getByText("Waiting for you")).toBeVisible({ timeout: 180_000 });
  await expect(page.getByRole("row", { name: /Tests Passed Passed/ })).toBeVisible();
  await expect(page.getByRole("row", { name: /Removed: return "Hello";/ })).toBeVisible();
  await expect(page.getByRole("row", { name: /Added: return name \? `Hello \$\{name\}` : "Hello";/ })).toBeVisible();
  await expect(page.getByText("greet-name.test.js")).toBeVisible();
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);
  await page.screenshot({ path: testInfo.outputPath("change.png"), fullPage: true });

  await page.getByRole("button", { name: "Accept the change" }).click();
  await expect(page.getByText("This change is part of your code.", { exact: false })).toBeVisible();
  await page.goto(projectUrl);
  await expect(page.getByRole("heading", { name: /Version 2 · with an accepted change/ })).toBeVisible();
  await page.getByText("Earlier versions").click();
  await expect(page.getByRole("button", { name: "Download version 1" })).toBeVisible();
  await expectAccessible(page);
  await page.screenshot({ path: testInfo.outputPath("code.png"), fullPage: true });
  const [download] = await Promise.all([
    page.waitForEvent("download"),
    page.getByRole("button", { name: "Download ZIP" }).click(),
  ]);
  await download.saveAs(testInfo.outputPath("greeter.zip"));
});
