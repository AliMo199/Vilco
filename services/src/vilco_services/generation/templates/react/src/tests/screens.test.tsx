import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { afterEach, describe, expect, it } from "vitest";
import { App } from "../app/App";
import { screens } from "../app/screens";

afterEach(cleanup);

function open(path: string) {
  render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

describe("screens", () => {
  it.each(screens)("$name opens at $path with one main heading", ({ path }) => {
    open(path);
    expect(screen.getAllByRole("main")).toHaveLength(1);
    expect(screen.getAllByRole("heading", { level: 1 })).toHaveLength(1);
  });

  it("explains unknown addresses", () => {
    open("/this-page-does-not-exist");
    expect(screen.getByText("Page not found")).toBeTruthy();
  });
});
