import type { CodeChange, CodeCheck } from "../../lib/types";

type Tone = "neutral" | "good" | "bad" | "active";

export const changeBadges: Record<CodeChange["status"], { label: string; tone: Tone }> = {
  Running: { label: "Working", tone: "active" },
  Proposed: { label: "Waiting for you", tone: "active" },
  Accepted: { label: "Accepted", tone: "good" },
  Discarded: { label: "Discarded", tone: "neutral" },
  Failed: { label: "Not possible", tone: "bad" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
};

const checkNames: Record<string, string> = {
  install: "Packages",
  typecheck: "Types",
  lint: "Code style",
  test: "Tests",
  build: "Build",
};

export function checkLabel({ name, directory }: Pick<CodeCheck, "name" | "directory">): string {
  const label = checkNames[name] ?? name;
  return directory === "" ? label : `${label} in ${directory}`;
}

export function statusBadge(status: string | undefined): { label: string; tone: Tone } {
  switch (status) {
    case "passed":
      return { label: "Passed", tone: "good" };
    case "failed":
      return { label: "Failed", tone: "bad" };
    default:
      return { label: "Not run", tone: "neutral" };
  }
}
