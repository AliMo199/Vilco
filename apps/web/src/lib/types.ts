// Mirrors the DTOs in Vilco.Application. Keep in step with /openapi/v1.json.

export type OrganizationRole = "Viewer" | "Member" | "Admin" | "Owner";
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
