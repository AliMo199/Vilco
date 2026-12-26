import type { GenerationScope, Project, ProjectStatus } from "../../lib/types";

export const scopeLabels: Record<GenerationScope, string> = {
  Fullstack: "Full stack",
  Ui: "User interface only",
  Backend: "Backend only",
};

type Tone = "neutral" | "active" | "good" | "bad";

export const statusLabels: Record<ProjectStatus, { label: string; tone: Tone }> = {
  Draft: { label: "Draft", tone: "neutral" },
  Uploading: { label: "Collecting designs", tone: "active" },
  Processing: { label: "Analyzing", tone: "active" },
  AnalysisReady: { label: "Analysis ready", tone: "good" },
  NeedsInput: { label: "Needs your input", tone: "active" },
  BlueprintReview: { label: "Blueprint review", tone: "active" },
  BlueprintApproved: { label: "Blueprint approved", tone: "good" },
  Generating: { label: "Generating", tone: "active" },
  Building: { label: "Building", tone: "active" },
  Testing: { label: "Testing", tone: "active" },
  Repairing: { label: "Improving", tone: "active" },
  ExportReady: { label: "Ready to export", tone: "good" },
  Failed: { label: "Failed", tone: "bad" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
  Archived: { label: "Archived", tone: "neutral" },
};

/** The same states mean something else when a project holds code. */
export function describeStatus({ kind, status }: Pick<Project, "kind" | "status">): { label: string; tone: Tone } {
  if (kind === "Code") {
    if (status === "Processing") {
      return { label: "Working", tone: "active" };
    }
    if (status === "AnalysisReady") {
      return { label: "Ready for changes", tone: "good" };
    }
  }
  return statusLabels[status];
}

export function describeKind({ kind, generationScope }: Pick<Project, "kind" | "generationScope">): string {
  return kind === "Code" ? "Existing code" : scopeLabels[generationScope];
}

const actionLabels: Record<string, string> = {
  "project.created": "created the project",
  "project.updated": "edited the project details",
  "project.archived": "archived the project",
  "project.deleted": "deleted the project",
  "design_asset.uploaded": "uploaded a design file",
  "design_asset.deleted": "deleted a design file",
  "job.cancel_requested": "cancelled a background task",
  "generation.started": "started generating the application",
  "generation.repair_started": "asked for a closer match with the design",
  "generation.cancelled": "cancelled generating the application",
  "generation.downloaded": "downloaded the generated project",
  "blueprint.built": "built a blueprint draft",
  "blueprint.revised": "started a new draft from an earlier blueprint",
  "blueprint.approved": "approved a blueprint",
  "requirement.added": "added a requirement",
  "code.uploaded": "uploaded code",
  "code.change_requested": "asked for a code change",
  "code.change_accepted": "accepted a code change",
  "code.change_discarded": "discarded a code change",
  "code.change_cancelled": "cancelled a code change",
  "analysis.started": "started a design analysis",
  "analysis.cancelled": "cancelled a design analysis",
};

export function describeAction(action: string): string {
  return actionLabels[action] ?? action;
}

export function formatDate(value: string): string {
  return new Date(value).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" });
}
