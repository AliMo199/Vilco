import AxeBuilder from "@axe-core/playwright";
import { expect, type Page, test } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { readdirSync, readFileSync } from "node:fs";
import { mailDirectory } from "../playwright.config";

const password = "correct horse battery staple";

async function register(page: Page, name: string): Promise<string> {
  const email = `${randomUUID()}@example.test`;
  await page.goto("/register");
  await page.getByLabel("Your name").fill(name);
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill(password);
  await page.getByLabel("Organization (optional)").fill(`${name} Studio`);
  await page.getByRole("button", { name: "Create account" }).click();
  await expect(page.getByRole("heading", { name: "Projects" })).toBeVisible();
  return email;
}

function readEmailedLink(email: string, kind: string): string {
  const messages = readdirSync(mailDirectory)
    .filter((file) => file.includes(kind))
    .sort()
    .map((file) => readFileSync(`${mailDirectory}/${file}`, "utf8"))
    .filter((content) => content.includes(`To: ${email}`));
  return messages.at(-1)?.trim().split("\n").at(-1) ?? "";
}

async function expectAccessible(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21aa", "wcag22aa"]).analyze();
  expect(violations.map((violation) => `${violation.id}: ${violation.nodes[0]?.html ?? ""}`)).toEqual([]);
}

async function expectNoSidewaysScroll(page: Page) {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
}

test("a new user uploads designs that only their organization can see", async ({ page, browser }, testInfo) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
  await expectAccessible(page);
  const picture = await page.screenshot();

  const email = await register(page, "Ada");
  await expect(page.getByText("Start with your screens")).toBeVisible();
  await expectAccessible(page);

  await page.goto(readEmailedLink(email, "confirm-email"));
  await page.getByRole("button", { name: "Confirm email address" }).click();
  await expect(page.getByText("Your email address is confirmed.")).toBeVisible();
  expect(page.url()).not.toContain("token");
  await page.getByRole("link", { name: "Continue to Vilco" }).click();

  await page.getByRole("link", { name: "New project" }).click();
  await page.getByLabel("Name", { exact: true }).fill("Storefront redesign");
  await page.getByLabel("Description (optional)").fill("Catalogue, basket and checkout.");
  await expectAccessible(page);
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(page.getByRole("heading", { name: "Storefront redesign" })).toBeVisible();

  await page.getByLabel("Add screenshots or design images").setInputFiles([
    { name: "sign-in.png", mimeType: "image/png", buffer: picture },
    { name: "fake.png", mimeType: "image/png", buffer: Buffer.from("<svg onload='alert(1)'></svg>".padEnd(80)) },
  ]);
  await expect(page.getByText("1 file uploaded.")).toBeVisible();
  await expect(page.getByRole("alert")).toContainText("fake.png: The file content is not a valid PNG");
  await expect(page.getByText("Ready", { exact: true })).toBeVisible();
  const preview = page.getByRole("img", { name: "Preview of sign-in.png" });
  await expect(preview).toBeVisible();
  await expect
    .poll(() => preview.evaluate((image) => (image as HTMLImageElement).naturalWidth))
    .toBeGreaterThan(0);
  await expect(page.getByText("Collecting designs")).toBeVisible();
  await expect(page.getByText("Ada uploaded a design file")).toBeVisible();
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);
  await page.screenshot({ path: testInfo.outputPath("project.png"), fullPage: true });
  const projectUrl = page.url();

  const otherContext = await browser.newContext();
  const outsider = await otherContext.newPage();
  await register(outsider, "Mallory");
  await outsider.goto(projectUrl);
  await expect(outsider.getByRole("alert")).toContainText("Project was not found.");
  await otherContext.close();

  await page.getByRole("button", { name: "Delete sign-in.png" }).click();
  await page.getByRole("button", { name: "Confirm deleting sign-in.png" }).click();
  await expect(page.getByText("No design files yet.")).toBeVisible();

  await page.getByRole("link", { name: "All projects" }).click();
  await expect(page.getByRole("link", { name: "Storefront redesign" })).toBeVisible();
  await expectNoSidewaysScroll(page);
  await page.screenshot({ path: testInfo.outputPath("dashboard.png"), fullPage: true });

  await page.getByRole("button", { name: "Sign out" }).click();
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
});

test("a forgotten password can be reset from the emailed link", async ({ page }) => {
  const email = await register(page, "Grace");
  await page.getByRole("button", { name: "Sign out" }).click();
  await page.getByRole("link", { name: "Forgot your password?" }).click();
  await expect(page.getByRole("heading", { name: "Reset your password" })).toBeVisible();
  await page.getByLabel("Email").fill(email);
  await page.getByRole("button", { name: "Send reset link" }).click();
  await expect(page.getByText("a reset link is on its way")).toBeVisible();

  await page.goto(readEmailedLink(email, "reset-password"));
  await page.getByLabel("New password").fill("another long passphrase");
  await page.getByRole("button", { name: "Save password" }).click();
  await expect(page.getByText("Your password is changed.")).toBeVisible();
  await page.getByRole("link", { name: "Back to sign in" }).click();
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill("another long passphrase");
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("heading", { name: "Projects" })).toBeVisible();
});

test("an owner can add a confirmed teammate", async ({ page, browser }) => {
  const context = await browser.newContext();
  const teammatePage = await context.newPage();
  const teammate = await register(teammatePage, "Linus");
  await teammatePage.goto(readEmailedLink(teammate, "confirm-email"));
  await teammatePage.getByRole("button", { name: "Confirm email address" }).click();
  await expect(teammatePage.getByText("Your email address is confirmed.")).toBeVisible();

  await register(page, "Margaret");
  await page.getByRole("link", { name: "Margaret Studio members" }).click();
  await page.getByLabel("Email").fill(teammate);
  await page.getByLabel("Role", { exact: true }).selectOption("Viewer");
  await page.getByRole("button", { name: "Add member" }).click();
  await expect(page.getByText("Member added.")).toBeVisible();
  await expect(page.getByLabel("Role for Linus")).toHaveValue("Viewer");
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);

  await teammatePage.goto("/");
  await expect(teammatePage.getByRole("link", { name: "Margaret Studio members" })).toBeVisible();
  await context.close();
});
