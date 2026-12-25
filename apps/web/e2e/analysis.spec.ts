import { expect, test } from "@playwright/test";
import { expectAccessible, expectNoSidewaysScroll, register } from "./helpers";

test("screens are analyzed, corrected and accepted", async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  // Vilco's own sign-in pages serve as realistic input.
  await page.goto("/login");
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
  const signIn = await page.screenshot();
  await page.goto("/register");
  await expect(page.getByRole("heading", { name: "Create your account" })).toBeVisible();
  const createAccount = await page.screenshot();

  await register(page, "Ada");
  await page.getByRole("link", { name: "New project" }).click();
  await page.getByLabel("Name", { exact: true }).fill("Analysis demo");
  await page.getByRole("button", { name: "Create project" }).click();
  await page.getByLabel("Add screenshots or design images").setInputFiles([
    { name: "sign-in.png", mimeType: "image/png", buffer: signIn },
    { name: "register.png", mimeType: "image/png", buffer: createAccount },
  ]);
  await expect(page.getByText("Ready", { exact: true })).toHaveCount(2);

  await expect(page.getByRole("radio", { name: /With an AI provider/ })).toBeDisabled();
  await expectAccessible(page);
  await page.getByRole("button", { name: "Analyze designs" }).click();
  await expect(page.getByText(/^Analyzing: /)).toBeVisible();
  await page.getByRole("link", { name: "Review analysis" }).click({ timeout: 60_000 });

  await expect(page.getByRole("heading", { name: "Review analysis" })).toBeVisible();
  const list = page.getByRole("list", { name: "Elements on this screen" });
  await page.getByRole("navigation", { name: "Screens" }).getByRole("button", { name: /^Sign in \(/ }).click();
  await expect(list.getByRole("button", { name: /^Password Input/ })).toBeVisible();
  const button = list.getByRole("button", { name: /^Sign in Button/ });
  await expect(button).toBeVisible();
  await expect(page.getByRole("img", { name: /screen$/ })).toBeVisible();
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);

  await button.click();
  await page.screenshot({ path: testInfo.outputPath("review.png"), fullPage: true });
  await page.getByLabel("Element name").fill("Sign-in button");
  await page.getByRole("button", { name: "Accept", exact: true }).click();
  await expect(list.getByRole("button", { name: /^Sign-in button Button Accepted/ })).toBeVisible();
  await expectAccessible(page);

  await list.getByRole("button", { name: /Not reviewed/ }).first().click();
  await page.getByRole("button", { name: "Reject", exact: true }).click();
  await expect(list.getByRole("button", { name: /Rejected/ })).toHaveCount(1);
  await page.getByRole("button", { name: /^Accept remaining/ }).click();
  await expect(list.getByRole("button", { name: /Not reviewed/ })).toHaveCount(0);

  // The correction survives a reload.
  await page.reload();
  await list.getByRole("button", { name: /^Sign-in button/ }).click();
  await expect(page.getByText("Edited by you")).toBeVisible();

  await expect(page.getByRole("heading", { name: "Design tokens" })).toBeVisible();
  await page.getByRole("button", { name: "Accept accent" }).click();
  const tokens = page.getByRole("region", { name: "Design tokens" });
  await expect(tokens.getByText("Accepted", { exact: true })).toHaveCount(1);
});
