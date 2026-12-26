import { expect, test } from "@playwright/test";
import { expectAccessible, expectNoSidewaysScroll, register } from "./helpers";

test("projects, organizations and accounts can be deleted for good", async ({ page }, testInfo) => {
  const email = await register(page, "Ada");
  await page.getByRole("link", { name: "New project" }).click();
  await page.getByLabel("Name", { exact: true }).fill("Old idea");
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(page.getByRole("heading", { name: "Old idea" })).toBeVisible();
  const projectUrl = page.url();

  await page.getByRole("button", { name: "Delete project" }).click();
  await page.getByLabel("Type Old idea to confirm").fill("old idea");
  await page.getByRole("button", { name: "Delete for good" }).click();
  await expect(page.getByText("Type the exact name to confirm.")).toBeVisible();
  await expectAccessible(page);
  await page.getByLabel("Type Old idea to confirm").fill("Old idea");
  await page.getByRole("button", { name: "Delete for good" }).click();
  await expect(page.getByText("Start with your screens")).toBeVisible();
  await page.goto(projectUrl);
  await expect(page.getByRole("alert")).toContainText("Project was not found.");

  await page.goto("/projects/new");
  await page.getByLabel("Name", { exact: true }).fill("New idea");
  await page.getByRole("button", { name: "Create project" }).click();
  await expect(page.getByRole("heading", { name: "New idea" })).toBeVisible();

  await page.getByRole("link", { name: "Ada Studio members" }).click();
  await page.getByRole("link", { name: "Usage and limits" }).click();
  await expect(page.getByRole("heading", { name: "Ada Studio usage" })).toBeVisible();
  await expect(page.getByText("1 of 100")).toBeVisible();
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);
  await page.screenshot({ path: testInfo.outputPath("usage.png"), fullPage: true });

  await page.getByRole("button", { name: "Delete organization" }).click();
  await page.getByLabel("Type Ada Studio to confirm").fill("Ada Studio");
  await page.getByRole("button", { name: "Delete for good" }).click();
  await page.getByLabel("Organization name").fill("Second try");
  await page.getByRole("button", { name: "Create organization" }).click();
  await expect(page.getByRole("link", { name: "Second try members" })).toBeVisible();

  await page.getByRole("link", { name: "Your account, Ada" }).click();
  await page.getByRole("button", { name: "Delete account" }).click();
  await expectAccessible(page);
  await page.getByLabel("Your password").fill("not my password");
  await page.getByRole("button", { name: "Delete for good" }).click();
  await expect(page.getByText("The password is incorrect.")).toBeVisible();
  await page.getByLabel("Your password").fill("correct horse battery staple");
  await page.getByRole("button", { name: "Delete for good" }).click();
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();

  await page.getByLabel("Email").fill(email);
  await page.getByLabel("Password").fill("correct horse battery staple");
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("alert")).toContainText("The email or password is incorrect.");
});
