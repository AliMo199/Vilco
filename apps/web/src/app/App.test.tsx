import { QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it, vi } from "vitest";
import { createQueryClient } from "../lib/session";
import { App } from "./App";

const account = { id: "u1", email: "ada@example.test", displayName: "Ada", emailConfirmed: true };
const project = {
  id: "p1",
  organizationId: "o1",
  name: "Storefront",
  description: "",
  status: "Uploading",
  kind: "Design",
  generationScope: "Fullstack",
  createdAtUtc: "2026-01-01T00:00:00Z",
  updatedAtUtc: "2026-01-01T00:00:00Z",
  archivedAtUtc: null,
  rowVersion: "AAA=",
};
const emptyPage = { items: [], pageNumber: 1, pageSize: 20, totalCount: 0 };

const localOnly = { ai: null, maxScreensPerRun: 30, maxCostPerRunUsd: 2 };

type Handler = { status?: number; body?: unknown };

function mockApi(routes: Record<string, Handler | (() => Handler)>) {
  const fetchMock = vi.fn((url: string, init: RequestInit) => {
    const key = `${init.method ?? "GET"} ${url.replace("/api/v1", "").split("?")[0] ?? ""}`;
    const route = routes[key] ?? { status: 404, body: { detail: `No mock for ${key}` } };
    const { status = 200, body } = typeof route === "function" ? route() : route;
    return Promise.resolve(new Response(body === undefined ? null : JSON.stringify(body), { status }));
  });
  vi.stubGlobal("fetch", fetchMock);
  return fetchMock;
}

function open(path: string) {
  render(
    <QueryClientProvider client={createQueryClient()}>
      <MemoryRouter initialEntries={[path]}>
        <App />
      </MemoryRouter>
    </QueryClientProvider>,
  );
}

function signedInRoutes(role: string) {
  return {
    "GET /auth/me": { body: account },
    "GET /organizations": { body: [{ id: "o1", name: "Acme", role, createdAtUtc: "2026-01-01T00:00:00Z" }] },
    "GET /projects/p1": { body: project },
    "GET /projects/p1/activity": { body: emptyPage },
    "GET /projects/p1/design-assets": { body: emptyPage },
    "GET /projects/p1/analysis": { body: emptyPage },
    "GET /projects/p1/analysis-options": { body: localOnly },
    "GET /projects/p1/blueprints": { body: [] },
    "GET /projects/p1/generation-jobs": { body: emptyPage },
  };
}

afterEach(cleanup);

describe("App", () => {
  it("returns to the requested page after signing in", async () => {
    let signedIn = false;
    mockApi({
      ...signedInRoutes("Owner"),
      "GET /auth/me": () => (signedIn ? { body: account } : { status: 401 }),
      "POST /auth/login": () => {
        signedIn = true;
        return { body: account };
      },
    });
    open("/projects/p1");

    await userEvent.type(await screen.findByLabelText("Email"), "ada@example.test");
    await userEvent.type(screen.getByLabelText("Password"), "a long passphrase");
    await userEvent.click(screen.getByRole("button", { name: "Sign in" }));

    expect(await screen.findByRole("heading", { name: "Storefront" })).toBeTruthy();
  });

  it("shows a server validation message on its field", async () => {
    mockApi({
      "GET /auth/me": { status: 401 },
      "POST /auth/register": {
        status: 400,
        body: { detail: "Taken.", errors: { email: ["This email is already in use."] } },
      },
    });
    open("/register");

    await userEvent.type(screen.getByLabelText("Your name"), "Ada");
    await userEvent.type(screen.getByLabelText("Email"), "ada@example.test");
    await userEvent.type(screen.getByLabelText("Password"), "a long passphrase");
    await userEvent.click(screen.getByRole("button", { name: "Create account" }));

    expect(await screen.findByText("This email is already in use.")).toBeTruthy();
    expect(screen.getByLabelText("Email").getAttribute("aria-invalid")).toBe("true");
  });

  it("hides editing from viewers", async () => {
    mockApi(signedInRoutes("Viewer"));
    open("/projects/p1");

    expect(await screen.findByText("No design files yet.")).toBeTruthy();
    expect(screen.queryByLabelText("Add screenshots or design images")).toBeNull();
    expect(screen.queryByRole("button", { name: "Archive project" })).toBeNull();
  });

  it("reports each failed file without hiding the successful ones", async () => {
    let uploads = 0;
    const fetchMock = mockApi({
      ...signedInRoutes("Member"),
      "POST /projects/p1/design-assets": () => {
        uploads += 1;
        return uploads === 1
          ? { status: 201, body: {} }
          : { status: 415, body: { detail: "The file content is not a valid image." } };
      },
    });
    open("/projects/p1");

    const input = await screen.findByLabelText("Add screenshots or design images");
    await userEvent.setup({ applyAccept: false }).upload(input, [
      new File(["a"], "good.png", { type: "image/png" }),
      new File(["b"], "fake.png", { type: "image/png" }),
      new File(["c"], "notes.txt", { type: "text/plain" }),
    ]);

    expect(await screen.findByText("1 file uploaded.")).toBeTruthy();
    const alert = screen.getByRole("alert");
    expect(alert.textContent).toContain("fake.png: The file content is not a valid image.");
    expect(alert.textContent).toContain("notes.txt: Use a PNG, JPEG or WebP image.");
    const headers = fetchMock.mock.calls.map(([, init]) => init.headers as Record<string, string>);
    expect(headers.every((header) => header["X-Vilco-Client"] === "web")).toBe(true);
  });

  it("says where screens go before an analysis with AI starts", async () => {
    const connected = { ...localOnly, ai: { kind: "Compatible", model: "llava", host: "localhost:11434" } };
    const fetchMock = mockApi({
      ...signedInRoutes("Member"),
      "GET /projects/p1/analysis-options": { body: connected },
      "POST /projects/p1/analysis": { status: 202, body: {} },
    });
    open("/projects/p1");
    await userEvent.click(await screen.findByLabelText(/With llava at localhost:11434/));
    expect(screen.getByText(/are sent to localhost:11434/)).toBeTruthy();
    expect(screen.queryByRole("link", { name: "Change the AI model" })).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "Analyze designs" }));
    const call = fetchMock.mock.calls.find(([url, init]) => url.endsWith("/analysis") && init.method === "POST");
    expect(call?.[1].body).toBe(JSON.stringify({ mode: "External" }));
  });

  it("connects a local model and explains a failed test", async () => {
    const connection = {
      kind: "Compatible",
      baseUrl: "http://localhost:11434/v1",
      model: "text-only",
      hasKey: false,
      inputPrice: 0,
      outputPrice: 0,
      contextTokens: 16000,
    };
    let saved = false;
    const fetchMock = mockApi({
      ...signedInRoutes("Admin"),
      "GET /organizations/o1/ai-connection": () => ({ body: { connection: saved ? connection : null } }),
      "POST /organizations/o1/ai-connection/models": { body: { models: ["text-only", "llava"], problem: null } },
      "PUT /organizations/o1/ai-connection": () => {
        saved = true;
        return { body: { connection } };
      },
      "POST /organizations/o1/ai-connection/test": { body: { works: false, problem: "It cannot read pictures." } },
    });
    open("/organizations/o1/ai");
    await userEvent.click(await screen.findByRole("button", { name: "Find models" }));
    await userEvent.click(await screen.findByRole("button", { name: "text-only" }));
    await userEvent.click(screen.getByRole("button", { name: "Save and test" }));
    expect(await screen.findByText(/the test failed. It cannot read pictures/)).toBeTruthy();
    const call = fetchMock.mock.calls.find(([, init]) => init.method === "PUT");
    expect(JSON.parse(call?.[1].body as string)).toEqual({
      kind: "Compatible",
      baseUrl: "http://localhost:11434/v1",
      apiKey: null,
      model: "text-only",
      inputPrice: null,
      outputPrice: null,
      contextTokens: null,
    });
    expect(await screen.findByRole("button", { name: "Remove text-only" })).toBeTruthy();
  });

  const generation = {
    id: "g1",
    projectId: "p1",
    blueprintVersionNumber: 1,
    status: "Succeeded",
    stage: "Finished",
    fileCount: 20,
    archiveSizeBytes: 2048,
    archiveSha256: "aa",
    failureSummary: null,
    repairOfId: null,
    repairAttempt: 0,
    repairOutcome: null,
    visualScore: 0.46,
    createdAtUtc: "2026-01-01T00:00:00Z",
    completedAtUtc: "2026-01-01T00:02:00Z",
  };
  const generationDetail = {
    generation,
    report: {
      adapter: "react-tailwind 1.2.0",
      environment: "Container",
      checks: [{ name: "visual_comparison", status: "warning", durationMs: 0, detail: "Sign in: 8 of 9 elements found." }],
      screens: [
        {
          name: "Sign in",
          similarity: 0.457,
          expectedElements: 9,
          foundElements: 8,
          differences: [{ kind: "position", severity: "low", element: "Email", message: "34 px too high" }],
        },
      ],
      knownLimitations: [],
    },
    captures: [{ id: "c1", screenName: "Sign in", assetId: null, width: 390, height: 844, hasDifference: true }],
    repair: { isAvailable: true, attemptsLeft: 2, reason: null },
    betterVersionId: null,
  };

  it("shows how a page differs and starts a repair", async () => {
    const repaired = {
      ...generationDetail,
      generation: { ...generation, id: "g2", repairOfId: "g1", repairAttempt: 1, repairOutcome: "NotImproved" },
      repair: { isAvailable: false, attemptsLeft: 1, reason: "This attempt did not help." },
      betterVersionId: "g1",
    };
    const fetchMock = mockApi({
      ...signedInRoutes("Member"),
      "GET /generation-jobs/g1": { body: generationDetail },
      "GET /generation-jobs/g2": { body: repaired },
      "POST /generation-jobs/g1/repair": { status: 202, body: repaired.generation },
      "POST /generation-jobs/g1/captures/c1/link": { body: { url: "/page.png" } },
      "POST /generation-jobs/g1/captures/c1/difference-link": { body: { url: "/difference.png" } },
      "POST /generation-jobs/g2/captures/c1/link": { body: { url: "/page.png" } },
    });
    open("/projects/p1/generations/g1");

    expect(await screen.findByText("8 of 9 elements found · similarity 46%")).toBeTruthy();
    expect(screen.getByText("34 px too high", { exact: false })).toBeTruthy();
    await userEvent.click(screen.getByRole("button", { name: "Mark differences on Sign in" }));
    expect(await screen.findByRole("img", { name: "Differences on Sign in, marked in red" })).toBeTruthy();
    await userEvent.click(screen.getByRole("button", { name: "Improve the match" }));

    const back = await screen.findByRole("link", { name: "Open the better version" });
    expect(back.getAttribute("href")).toBe("/projects/p1/generations/g1");
    expect(screen.queryByRole("button", { name: "Improve the match" })).toBeNull();
    expect(fetchMock.mock.calls.filter(([url]) => url.endsWith("/repair"))).toHaveLength(1);
  });

  it("does not offer a repair to viewers", async () => {
    mockApi({
      ...signedInRoutes("Viewer"),
      "GET /generation-jobs/g1": { body: generationDetail },
      "POST /generation-jobs/g1/captures/c1/link": { body: { url: "/page.png" } },
    });
    open("/projects/p1/generations/g1");
    expect(await screen.findByRole("heading", { name: "Match with your design" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Improve the match" })).toBeNull();
  });

  it("shows usage and asks for the name before deleting an organization", async () => {
    const fetchMock = mockApi({
      ...signedInRoutes("Owner"),
      "GET /projects": { body: emptyPage },
      "GET /organizations/o1/usage": {
        body: {
          monthStartUtc: "2026-12-01T00:00:00Z",
          items: [
            { key: "storage_bytes", used: 1048576, limit: 5242880 },
            { key: "ai_cost_usd", used: 1.5, limit: 50 },
            { key: "build_minutes", used: 2.25, limit: null },
          ],
        },
      },
      "POST /organizations/o1/delete": { status: 202 },
    });
    open("/organizations/o1/usage");
    expect(await screen.findByText("1 MB of 5 MB")).toBeTruthy();
    expect(screen.getByText("$1.50 of $50.00")).toBeTruthy();
    await userEvent.click(screen.getByRole("button", { name: "Delete organization" }));
    await userEvent.type(screen.getByLabelText("Type Acme to confirm"), "Acme");
    await userEvent.click(screen.getByRole("button", { name: "Delete for good" }));
    expect(await screen.findByRole("heading", { name: "Projects" })).toBeTruthy();
    const call = fetchMock.mock.calls.find(([url]) => url.endsWith("/delete"));
    expect(call?.[1].body).toBe(JSON.stringify({ name: "Acme" }));
  });

  it("does not let members delete projects", async () => {
    mockApi(signedInRoutes("Member"));
    open("/projects/p1");
    expect(await screen.findByRole("heading", { name: "Storefront" })).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Delete project" })).toBeNull();
  });

  it("shows a proposed change and lets a member accept it", async () => {
    const check = { directory: "", name: "test", durationMs: 5, log: "" };
    const detail = {
      change: {
        id: "c1",
        projectId: "p1",
        baseVersionNumber: 1,
        request: "Say hello",
        status: "Proposed",
        stage: "Checking",
        attempt: 1,
        model: "coder",
        summary: "It says hello.",
        madeChecksWorse: true,
        failureSummary: null,
        createdAtUtc: "2026-01-01T00:00:00Z",
      },
      files: [
        {
          path: "src/a.ts",
          kind: "modified",
          added: 1,
          removed: 1,
          isTest: false,
          hunks: [
            {
              oldStart: 4,
              newStart: 4,
              lines: [
                { kind: "Same", text: "<b>kept</b>" },
                { kind: "Removed", text: "hi" },
                { kind: "Added", text: "hello" },
              ],
            },
          ],
        },
      ],
      before: { checks: [{ ...check, status: "passed" }], failureMessage: null },
      after: { checks: [{ ...check, status: "failed", log: "expected hello" }], failureMessage: null },
      noChecksReason: null,
      suppressions: ["// @ts-ignore"],
      estimatedCostUsd: 0,
      canAccept: true,
    };
    const fetchMock = mockApi({
      ...signedInRoutes("Member"),
      "GET /projects/p1": { body: { ...project, kind: "Code", status: "AnalysisReady" } },
      "GET /projects/p1/code": { body: { current: null, versions: [], changes: [], ai: null } },
      "GET /code-changes/c1": { body: detail },
      "POST /code-changes/c1/accept": { body: {} },
    });
    open("/projects/p1/changes/c1");
    const row = await screen.findByRole("row", { name: /5\s+Removed:.*hi/ });
    expect(row).toBeTruthy();
    expect(screen.getByRole("row", { name: /5\s+Added:.*hello/ })).toBeTruthy();
    expect(screen.getByText(/<b>kept<\/b>/)).toBeTruthy();
    expect(screen.getByRole("row", { name: /Tests Passed Failed/ })).toBeTruthy();
    expect(screen.getByText(/A check that passed before fails/)).toBeTruthy();
    expect(screen.getByText("// @ts-ignore")).toBeTruthy();
    await userEvent.click(screen.getByRole("button", { name: "Accept the change" }));
    expect(fetchMock.mock.calls.some(([url]) => url.endsWith("/code-changes/c1/accept"))).toBe(true);
  });

  it("offers a retry when loading fails", async () => {
    mockApi({ ...signedInRoutes("Owner"), "GET /projects": { status: 403, body: { detail: "Not allowed." } } });
    open("/");

    expect((await screen.findByRole("alert")).textContent).toContain("Not allowed.");
    expect(screen.getByRole("button", { name: "Try again" })).toBeTruthy();
  });
});
