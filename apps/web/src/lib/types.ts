// Mirrors the DTOs in Vilco.Application. Keep in step with /openapi/v1.json.

export type OrganizationRole = "Viewer" | "Member" | "Admin" | "Owner";
export type ProjectKind = "Design" | "Code";
export type GenerationScope = "Ui" | "Backend" | "Fullstack";
export type AssetProcessingStatus = "Pending" | "Ready" | "Failed" | "Cancelled";
export type ProjectStatus =
  | "Draft"
  | "Uploading"
  | "Processing"
  | "AnalysisReady"
  | "NeedsInput"
  | "BlueprintReview"
  | "BlueprintApproved"
  | "Generating"
  | "Building"
  | "Testing"
  | "Repairing"
  | "ExportReady"
  | "Failed"
  | "Cancelled"
  | "Archived";

export interface Account {
  id: string;
  email: string;
  displayName: string;
  emailConfirmed: boolean;
}

export interface Organization {
  id: string;
  name: string;
  role: OrganizationRole;
  createdAtUtc: string;
}

export interface Member {
  userId: string;
  email: string;
  displayName: string;
  role: OrganizationRole;
  createdAtUtc: string;
}

export interface Project {
  id: string;
  organizationId: string;
  name: string;
  description: string;
  status: ProjectStatus;
  kind: ProjectKind;
  generationScope: GenerationScope;
  createdAtUtc: string;
  updatedAtUtc: string;
  archivedAtUtc: string | null;
  rowVersion: string;
}

export interface DesignAsset {
  id: string;
  projectId: string;
  fileName: string;
  mediaType: string;
  fileSizeBytes: number;
  width: number;
  height: number;
  processingStatus: AssetProcessingStatus;
  createdAtUtc: string;
}

export interface ActivityEntry {
  id: string;
  action: string;
  resourceType: string;
  resourceId: string;
  actorName: string | null;
  occurredAtUtc: string;
}

export interface ContentLink {
  url: string;
  expiresAtUtc: string;
}

export type AnalysisMode = "Local" | "External";
export type AnalysisRunStatus = "Running" | "Completed" | "Failed" | "Cancelled";
export type ScreenStatus = "Pending" | "Ready" | "Failed" | "Cancelled";
export type ReviewStatus = "Pending" | "Accepted" | "Rejected" | "NeedsClarification";
export type EvidenceStatus =
  | "Observed"
  | "Inferred"
  | "UserConfirmed"
  | "ManuallyEdited"
  | "Unknown"
  | "Conflicted";

export type AiKind = "Anthropic" | "OpenAi" | "Compatible";

export interface AiConnection {
  kind: AiKind;
  baseUrl: string | null;
  model: string;
  hasKey: boolean;
  inputPrice: number;
  outputPrice: number;
  contextTokens: number;
}

export interface AnalysisOptions {
  ai: { kind: AiKind; model: string; host: string } | null;
  maxScreensPerRun: number;
  maxCostPerRunUsd: number;
}

export interface AnalysisRunSummary {
  id: string;
  mode: AnalysisMode;
  provider: string | null;
  model: string | null;
  status: AnalysisRunStatus;
  failureSummary: string | null;
  createdAtUtc: string;
  completedAtUtc: string | null;
}

export interface ScreenSummary {
  id: string;
  assetId: string;
  name: string;
  purpose: string;
  width: number;
  height: number;
  status: ScreenStatus;
  failureSummary: string | null;
  reviewStatus: ReviewStatus;
  elementCount: number;
  pendingCount: number;
}

export interface DesignToken {
  id: string;
  category: "color" | "typography" | "radius";
  name: string;
  value: string;
  usageCount: number;
  isEdited: boolean;
  reviewStatus: ReviewStatus;
  rowVersion: string;
}

export interface ScreenLink {
  id: string;
  fromScreenId: string;
  elementId: string;
  elementName: string;
  toScreenId: string;
  reason: string;
  reviewStatus: ReviewStatus;
  rowVersion: string;
}

export interface AnalysisRun {
  run: AnalysisRunSummary;
  isEditable: boolean;
  estimatedCostUsd: number;
  screens: ScreenSummary[];
  tokens: DesignToken[];
  links: ScreenLink[];
  sharedPatterns: { type: string; text: string; screenIds: string[] }[];
}

/** Fractions of the screen size. */
export interface Bounds {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface DesignElement {
  id: string;
  parentId: string | null;
  type: string;
  name: string;
  text: string | null;
  bounds: Bounds;
  evidenceStatus: EvidenceStatus;
  confidence: "low" | "medium" | "high" | null;
  reviewStatus: ReviewStatus;
  rowVersion: string;
}

export interface ScreenDetail {
  screen: ScreenSummary;
  warnings: string[];
  elements: DesignElement[];
  rowVersion: string;
}

export interface Question {
  id: string;
  prompt: string;
  reason: string;
  options: { value: string; label: string; textLabel: string | null }[];
  status: "Open" | "Answered" | "Undecided";
  answerValue: string | null;
  answerText: string | null;
  rowVersion: string;
}

export type RequirementType = "Functional" | "NonFunctional" | "Constraint" | "Assumption";
export type RequirementPriority = "Critical" | "High" | "Medium" | "Low";

export interface Requirement {
  id: string;
  key: string;
  title: string;
  description: string;
  type: RequirementType;
  priority: RequirementPriority;
  evidenceStatus: EvidenceStatus;
  reviewStatus: ReviewStatus;
  isFromQuestion: boolean;
  rowVersion: string;
}

export interface BlueprintVersion {
  id: string;
  versionNumber: number;
  status: "Draft" | "Approved" | "Discarded";
  contentHash: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  approvedByName: string | null;
  approvedAtUtc: string | null;
  rowVersion: string;
}

export interface BlueprintField {
  name: string;
  label: string;
  type: string;
  required: boolean;
}

export interface BlueprintEntity {
  id: string;
  name: string;
  label: string;
  fields: BlueprintField[];
}

export interface BlueprintOperation {
  id: string;
  entityId: string;
  action: string;
  method: string;
  path: string;
  access: string;
}

/** The parts a user can edit. The server fills in everything else. */
export interface BlueprintEdit {
  application: { name: string; description: string; kind: string; locale: string | null };
  scope: string;
  routes: { path: string; screenId: string }[];
  dataModel: { entities: BlueprintEntity[] };
  api: { operations: BlueprintOperation[] };
}

export interface BlueprintDocument extends Omit<BlueprintEdit, "scope"> {
  target: { scope: string };
  screens: { id: string; name: string }[];
  components: { id: string; name: string; screenId: string }[];
  interactions: {
    id: string;
    sourceComponentId: string;
    actionType: string;
    targetId: string | null;
    confirmationStatus: string;
  }[];
  requirements: { id: string; key: string; title: string }[];
}

export interface BlueprintDetail {
  version: BlueprintVersion;
  isOutdated: boolean;
  document: BlueprintDocument;
  issues: { severity: "Error" | "Warning"; code: string; subjectId: string; message: string }[];
}

export interface BlueprintChange {
  section: string;
  label: string;
  kind: "Added" | "Removed" | "Changed";
  fields: string[];
}

export interface Generation {
  id: string;
  projectId: string;
  blueprintVersionNumber: number;
  status: "Running" | "Succeeded" | "Failed" | "Cancelled";
  stage: "WritingFiles" | "Building" | "Inspecting" | "Packaging" | "Finished";
  fileCount: number;
  archiveSizeBytes: number;
  archiveSha256: string | null;
  failureSummary: string | null;
  repairOfId: string | null;
  repairAttempt: number;
  repairOutcome: "Improved" | "NotImproved" | null;
  visualScore: number | null;
  createdAtUtc: string;
  completedAtUtc: string | null;
}

export interface ReportScreen {
  name: string;
  similarity: number | null;
  expectedElements: number;
  foundElements: number;
  differences: { kind: string; severity: string; element: string; message: string }[];
}

export interface Usage {
  monthStartUtc: string;
  items: { key: string; used: number; limit: number | null }[];
}

export interface Capture {
  id: string;
  screenName: string;
  assetId: string | null;
  width: number;
  height: number;
  hasDifference: boolean;
}

export interface GenerationDetail {
  generation: Generation;
  report: {
    adapter: string;
    environment: string;
    checks: { name: string; status: string; durationMs: number; detail: string }[];
    /** In the same order as the captures. */
    screens: ReportScreen[];
    knownLimitations: string[];
  };
  captures: Capture[];
  repair: { isAvailable: boolean; attemptsLeft: number; reason: string | null };
  betterVersionId: string | null;
}

export interface CodeCheck {
  directory: string;
  name: string;
  status: string;
  durationMs: number;
  log: string;
}

export interface CodeCheckResult {
  checks: CodeCheck[];
  failureMessage: string | null;
}

export interface CodeVersion {
  id: string;
  number: number;
  fileName: string;
  sizeBytes: number;
  status: "Checking" | "Ready" | "Rejected";
  failureSummary: string | null;
  overview: {
    files: number;
    ignored: number;
    languages: { name: string; files: number }[];
    withheld: string[];
    noChecksReason: string | null;
  } | null;
  checks: CodeCheckResult | null;
  changeId: string | null;
  createdAtUtc: string;
}

export interface CodeChange {
  id: string;
  projectId: string;
  baseVersionNumber: number;
  request: string;
  status: "Running" | "Proposed" | "Accepted" | "Discarded" | "Failed" | "Cancelled";
  stage: "Writing" | "Checking";
  attempt: number;
  model: string;
  summary: string | null;
  madeChecksWorse: boolean | null;
  failureSummary: string | null;
  createdAtUtc: string;
}

export interface Codebase {
  current: CodeVersion | null;
  versions: CodeVersion[];
  changes: CodeChange[];
  ai: AnalysisOptions["ai"];
}

export interface DiffFile {
  path: string;
  kind: "added" | "modified" | "deleted";
  added: number;
  removed: number;
  isTest: boolean;
  hunks: { oldStart: number; newStart: number; lines: { kind: "Same" | "Removed" | "Added"; text: string }[] }[];
}

export interface CodeChangeDetail {
  change: CodeChange;
  files: DiffFile[];
  before: CodeCheckResult | null;
  after: CodeCheckResult | null;
  noChecksReason: string | null;
  suppressions: string[];
  estimatedCostUsd: number;
  canAccept: boolean;
}

export interface Page<T> {
  items: T[];
  pageNumber: number;
  pageSize: number;
  totalCount: number;
}

const roleRank: Record<OrganizationRole, number> = { Viewer: 1, Member: 2, Admin: 3, Owner: 4 };

/** Decides what to show. The API enforces the same rules on every request. */
export function hasRole(role: OrganizationRole | undefined, minimum: OrganizationRole): boolean {
  return role !== undefined && roleRank[role] >= roleRank[minimum];
}
