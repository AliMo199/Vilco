import { expect, test } from "@playwright/test";
import { expectAccessible, expectNoSidewaysScroll, register } from "./helpers";

test("screens become an approved blueprint", async ({ page }, testInfo) => {
  test.setTimeout(720_000);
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

  // Guided questions.
  await page.getByRole("link", { name: "Continue to questions" }).click();
  await expect(page.getByRole("heading", { name: /questions open$/ })).toBeVisible();
  await expectAccessible(page);
  const question = (prompt: RegExp) => page.getByRole("listitem").filter({ has: page.getByRole("group", { name: prompt }) });
  const answer = async (prompt: RegExp, option: string, text?: string) => {
    const card = question(prompt);
    await card.getByRole("radio", { name: option, exact: true }).check();
    if (text !== undefined) {
      await card.getByRole("textbox").fill(text);
    }
    await card.getByRole("button", { name: "Save answer" }).click();
    await expect(card.getByText("Answered", { exact: true })).toBeVisible();
  };
  await answer(/^What kind of application/, "An internal tool for a team");
  await answer(/^Who may use it/, "Signed-in people, who share the same data");
  await answer(/information entered on “Create your account”/, "It is saved as a new record", "Member");
  await answer(/“Create account” on/, "Sends the information entered on the screen");
  await answer(/information entered on “Sign in”/, "It signs the person in");
  await answer(/uses “Sign in” on “Sign in”/, "Sends the information entered on the screen");
  await page.reload();
  await expect(question(/^Who may use it/).getByText("Answered", { exact: true })).toBeVisible();

  // The rest stays undecided, which is allowed.
  const open = page.getByRole("listitem").filter({ has: page.getByText("Open", { exact: true }) });
  for (let remaining = await open.count(); remaining > 0; remaining -= 1) {
    await open.first().getByRole("button", { name: "Leave undecided" }).click();
    await expect(open).toHaveCount(remaining - 1);
  }
  await expect(page.getByRole("heading", { name: "All questions are settled" })).toBeVisible();
  await expectNoSidewaysScroll(page);

  // Blueprint: a mistake blocks approval, and fixing it allows approval.
  await page.getByRole("button", { name: "Build blueprint" }).click();
  await expect(page.getByRole("heading", { name: "Blueprint version 1" })).toBeVisible();
  await expect(page.getByRole("group", { name: "Member", exact: true })).toBeVisible();
  await expect(page.getByLabel("Field label").first()).toHaveValue("Your name");
  await expectAccessible(page);
  await page.getByLabel("Name in code", { exact: true }).fill("Task");
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByText("“Task” cannot be used as a record name.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Approve version 1" })).toBeDisabled();
  await page.getByLabel("Name in code", { exact: true }).fill("Member");
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByText("Fix before approving")).toBeHidden();
  await expectNoSidewaysScroll(page);
  await page.screenshot({ path: testInfo.outputPath("blueprint.png"), fullPage: true });
  await page.getByRole("button", { name: "Approve version 1" }).click();
  await expect(page.getByText(/^Approved by Ada/)).toBeVisible();
  await expect(page.getByLabel("Application name")).toBeDisabled();
  await expectAccessible(page);

  // The application is generated, built in the sandbox and downloaded.
  const blueprintUrl = page.url();
  await page.getByRole("button", { name: "Generate application" }).click();
  await expect(page.getByRole("heading", { name: "Generated application" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Your project is ready" })).toBeVisible({ timeout: 240_000 });
  await expect(page.getByRole("listitem").filter({ hasText: "Production build" }).getByText("Passed")).toBeVisible();
  const integration = page.getByRole("listitem").filter({ hasText: "Screens, backend and database work together" });
  await expect(integration.getByText("Passed")).toBeVisible();
  await expect(integration.getByText(/saved one Member through the page/)).toBeVisible();
  await expect(page.getByRole("img", { name: /^The generated page/ })).toHaveCount(2);
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);
  await page.getByRole("img", { name: /^The generated page/ }).last().scrollIntoViewIfNeeded();
  await page.waitForLoadState("networkidle");
  await page.screenshot({ path: testInfo.outputPath("generation.png"), fullPage: true });
  const [download] = await Promise.all([
    page.waitForEvent("download"),
    page.getByRole("button", { name: "Download ZIP" }).click(),
  ]);
  await download.saveAs(testInfo.outputPath("project.zip"));

  // The pages were compared with the designs. One repair corrects the spacing and keeps the first version.
  await expect(page.getByText(/elements found · similarity \d+%/)).toHaveCount(2);
  const packages = page.getByRole("listitem").filter({ hasText: "Known security problems in packages" });
  await expect(packages.getByText(/^(Passed|Not run)$/)).toBeVisible();
  await page.getByRole("button", { name: /^Mark differences on/ }).first().click();
  await expect(page.getByRole("img", { name: /^Differences on/ })).toBeVisible();
  const firstVersion = page.url();
  await page.getByRole("button", { name: "Improve the match" }).click();
  await expect(page.getByText("attempt 1 to match your design")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Your project is ready" })).toBeVisible({ timeout: 240_000 });
  await expect(page.getByText("This version matches your design better than the one it was made from.")).toBeVisible();
  await expectAccessible(page);
  await expectNoSidewaysScroll(page);
  await page.getByRole("img", { name: /^The generated page/ }).last().scrollIntoViewIfNeeded();
  await page.waitForLoadState("networkidle");
  await page.screenshot({ path: testInfo.outputPath("improved.png"), fullPage: true });
  await page.goto(firstVersion);
  await expect(page.getByRole("link", { name: "Open the better version" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Download ZIP" })).toBeEnabled();

  // A new draft shows what changed.
  await page.goto(blueprintUrl);
  await page.getByRole("button", { name: "Create a new draft from this version" }).click();
  await expect(page.getByRole("heading", { name: "Blueprint version 2" })).toBeVisible();
  await page.getByLabel("Application name").fill("Member desk");
  await page.getByRole("button", { name: "Save draft" }).click();
  await page.getByLabel("Show what changed since").selectOption({ label: "Version 1 (approved)" });
  await expect(page.getByText("Changed application details (name)")).toBeVisible();
  await page.getByLabel("Description", { exact: true }).fill("Keeps members in one place.");
  await page.getByRole("button", { name: "Save draft" }).click();
  await expect(page.getByText("Changed application details (name, description)")).toBeVisible();
});
