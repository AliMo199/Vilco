import type { EvidenceStatus, ReviewStatus } from "../../lib/types";

export const elementTypes = [
  "container", "header", "footer", "sidebar", "navigation", "card", "list", "list_item", "table", "form",
  "modal", "tab", "button", "link", "input", "select", "checkbox", "radio", "toggle", "heading", "text",
  "image", "icon", "badge", "chart", "divider", "unknown",
];

export function typeLabel(type: string): string {
  const words = type.replaceAll("_", " ");
  return words.charAt(0).toUpperCase() + words.slice(1);
}

export const reviewLabels: Record<ReviewStatus, { label: string; tone: "neutral" | "good" | "bad" | "active" }> = {
  Pending: { label: "Not reviewed", tone: "neutral" },
  Accepted: { label: "Accepted", tone: "good" },
  Rejected: { label: "Rejected", tone: "bad" },
  NeedsClarification: { label: "Unsure", tone: "active" },
};

export const evidenceLabels: Record<EvidenceStatus, string> = {
  Observed: "Measured in the image",
  Inferred: "A guess",
  UserConfirmed: "Confirmed by you",
  ManuallyEdited: "Edited by you",
  Unknown: "Unknown",
  Conflicted: "Conflicting evidence",
};

const providerNames: Record<string, string> = { Anthropic: "Anthropic", OpenAi: "OpenAI", Compatible: "Your AI service" };

export function providerName(provider: string): string {
  return providerNames[provider] ?? provider;
}
