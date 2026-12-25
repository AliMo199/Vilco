import AxeBuilder from "@axe-core/playwright";
import { expect, type Page } from "@playwright/test";
import { randomUUID } from "node:crypto";
import { readdirSync, readFileSync } from "node:fs";
import { mailDirectory } from "../playwright.config";

const password = "correct horse battery staple";

export async function register(page: Page, name: string): Promise<string> {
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

export function readEmailedLink(email: string, kind: string): string {
  const messages = readdirSync(mailDirectory)
    .filter((file) => file.includes(kind))
    .sort()
    .map((file) => readFileSync(`${mailDirectory}/${file}`, "utf8"))
    .filter((content) => content.includes(`To: ${email}`));
  return messages.at(-1)?.trim().split("\n").at(-1) ?? "";
}

export async function expectAccessible(page: Page) {
  const { violations } = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21aa", "wcag22aa"]).analyze();
  expect(violations.map((violation) => `${violation.id}: ${violation.nodes[0]?.html ?? ""}`)).toEqual([]);
}

export async function expectNoSidewaysScroll(page: Page) {
  const overflow = await page.evaluate(
    () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
  );
  expect(overflow).toBeLessThanOrEqual(0);
}
