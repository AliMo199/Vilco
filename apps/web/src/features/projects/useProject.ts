import { useQuery } from "@tanstack/react-query";
import { api } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import { hasRole, type Project } from "../../lib/types";

/** Loads a project with what the current user may do to it. */
export function useProject(projectId: string) {
  const organizations = useOrganizations();
  const project = useQuery({
    queryKey: ["project", projectId],
    queryFn: () => api<Project>("GET", `/projects/${projectId}`),
  });
  const role = organizations.data?.find((candidate) => candidate.id === project.data?.organizationId)?.role;
  const isLocked = project.data?.status === "Archived" || project.data?.status === "Processing";
  return {
    project: project.data,
    error: project.error ?? organizations.error,
    canEdit: project.data !== undefined && !isLocked && hasRole(role, "Member"),
    isLoading: project.isPending || organizations.isPending,
  };
}
