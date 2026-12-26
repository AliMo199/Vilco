import { expect, test } from "@playwright/test";
import { aiPort } from "../playwright.config";
import { expectAccessible, expectNoSidewaysScroll, register } from "./helpers";

test("a model on this computer analyzes the screens", async ({ page }, testInfo) => {
  test.setTimeout(120_000);
  await page.goto("/login");
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
  const picture = await page.screenshot();
  await register(page, "Ada");
  await page.getByRole("link", { name: "Ada Studio members" }).click();
  await page.getByRole("link", { name: "AI model" }).click();
  await expectAccessible(page);

  // Nothing listens at the default address of this test, so the form has to say so.
  await page.getByLabel("AI service").selectOption({ label: "Another service with OpenAI's interface" });
  await page.getByLabel("Address").fill("http://localhost:9/v1");
  await page.getByRole("button", { name: "Find models" }).click();
  await expect(page.getByText(/Nothing answered at this address/)).toBeVisible({ timeout: 20_000 });

  await page.getByLabel("Address").fill(`http://localhost:${aiPort}/v1`);
  await page.getByRole("button", { name: "Find models" }).click();
  await page.getByRole("button", { name: "small-vision" }).click();
  await page.getByRole("button", { name: "Save and test" }).click();
  await expect(page.getByText("Saved. The model answers and can read pictures.")).toBeVisible();
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);
  await page.screenshot({ path: testInfo.outputPath("ai-model.png"), fullPage: true });

  await page.goto("/projects/new");
  await page.getByLabel("Name", { exact: true }).fill("With AI");
  await page.getByRole("button", { name: "Create project" }).click();
  await page
    .getByLabel("Add screenshots or design images")
    .setInputFiles([{ name: "sign-in.png", mimeType: "image/png", buffer: picture }]);
  await expect(page.getByText("Ready", { exact: true })).toBeVisible();
  await page.getByLabel(`With small-vision at localhost:${aiPort}`).check();
  await page.getByRole("button", { name: "Analyze designs" }).click();
  await page.getByRole("link", { name: "Review analysis" }).click({ timeout: 60_000 });
  await expect(page.getByText(/Analyzed by Your AI service \(small-vision\)/)).toBeVisible();
  await expect(page.getByText("Named by the model").first()).toBeVisible();
});
