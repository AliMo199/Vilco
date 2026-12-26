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
  generationScope: "Fullstack",
  createdAtUtc: "2026-01-01T00:00:00Z",
  updatedAtUtc: "2026-01-01T00:00:00Z",
  archivedAtUtc: null,
  rowVersion: "AAA=",
};
const emptyPage = { items: [], pageNumber: 1, pageSize: 20, totalCount: 0 };

const localOnly = { externalProvider: null, externalAllowed: false, maxScreensPerRun: 30, maxCostPerRunUsd: 2 };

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

  it("keeps screens inside Vilco until an admin allows the provider", async () => {
    const withProvider = { ...localOnly, externalProvider: { provider: "openai", model: "test-model" } };
    const fetchMock = mockApi({
      ...signedInRoutes("Member"),
      "GET /projects/p1/analysis-options": { body: withProvider },
    });
    open("/projects/p1");

    await userEvent.click(await screen.findByRole("radio", { name: /With OpenAI/ }));
    expect(screen.getByText(/would be sent to OpenAI/)).toBeTruthy();
    expect(screen.getByText("Ask an organization admin to allow this.")).toBeTruthy();
    expect(screen.queryByRole("button", { name: /Allow sending/ })).toBeNull();
    const start = screen.getByRole("button", { name: "Analyze designs" });
    expect(start.hasAttribute("disabled")).toBe(true);
    await userEvent.click(start);
    expect(fetchMock.mock.calls.some(([, init]) => init.method === "POST")).toBe(false);
  });

  it("offers a retry when loading fails", async () => {
    mockApi({ ...signedInRoutes("Owner"), "GET /projects": { status: 403, body: { detail: "Not allowed." } } });
    open("/");

    expect((await screen.findByRole("alert")).textContent).toContain("Not allowed.");
    expect(screen.getByRole("button", { name: "Try again" })).toBeTruthy();
  });
});
