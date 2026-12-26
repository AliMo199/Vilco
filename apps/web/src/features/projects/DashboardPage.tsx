import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading, PageHeading, TextField } from "../../components/ui";
import { api } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import { hasRole, type Page, type Project } from "../../lib/types";
import { formatDate, scopeLabels, statusLabels } from "./labels";

/** For people whose last organization was deleted. */
function NewOrganization() {
  const client = useQueryClient();
  const create = useMutation({
    mutationFn: (name: string) => api("POST", "/organizations", { name }),
    onSuccess: () => client.invalidateQueries({ queryKey: ["organizations"] }),
  });
  return (
    <form
      className="max-w-xl space-y-4 rounded-lg border border-line bg-white p-5"
      onSubmit={(event) => {
        event.preventDefault();
        create.mutate(new FormData(event.currentTarget).get("name") as string);
      }}
    >
      <h2 className="font-semibold">Create an organization</h2>
      {create.isError && <ErrorNotice error={create.error} />}
      <TextField label="Organization name" name="name" required maxLength={120} hint="Projects belong to an organization." />
      <Button type="submit" disabled={create.isPending}>
        Create organization
      </Button>
    </form>
  );
}

export function DashboardPage() {
  const [page, setPage] = useState(1);
  const [includeArchived, setIncludeArchived] = useState(false);
  const organizations = useOrganizations();
  const projects = useQuery({
    queryKey: ["projects", { page, includeArchived }],
    queryFn: () => api<Page<Project>>("GET", `/projects?page=${page}&pageSize=12&includeArchived=${includeArchived}`),
    placeholderData: keepPreviousData,
  });
  const canCreate = organizations.data?.some((organization) => hasRole(organization.role, "Member")) ?? false;
  const names = new Map(organizations.data?.map((organization) => [organization.id, organization.name]));

  return (
    <div className="space-y-6">
      <PageHeading title="Projects">
        {canCreate && (
          <Link className={buttonClass()} to="/projects/new">
            New project
          </Link>
        )}
      </PageHeading>
      {organizations.data?.length === 0 && <NewOrganization />}
      <label className="inline-flex min-h-10 items-center gap-2 text-sm">
        <input
          type="checkbox"
          className="size-4"
          checked={includeArchived}
          onChange={(event) => {
            setIncludeArchived(event.target.checked);
            setPage(1);
          }}
        />
        Show archived projects
      </label>
      {projects.isPending && <Loading label="Loading projects…" />}
      {projects.isError && <ErrorNotice error={projects.error} onRetry={() => void projects.refetch()} />}
      {projects.data?.totalCount === 0 && (
        <div className="rounded-lg border border-dashed border-slate-400 bg-white px-6 py-14 text-center">
          <h2 className="font-semibold">Start with your screens</h2>
          <p className="mx-auto mt-2 max-w-md text-sm text-muted">
            A project holds the screenshots and designs for one application. Create one, then add your images.
          </p>
        </div>
      )}
      {projects.data !== undefined && projects.data.items.length > 0 && (
        <ul className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {projects.data.items.map((project) => (
            <li key={project.id} className="relative rounded-lg border border-line bg-white p-5 hover:border-accent">
              <Badge tone={statusLabels[project.status].tone}>{statusLabels[project.status].label}</Badge>
              <h2 className="mt-3 font-semibold break-words">
                <Link className="after:absolute after:inset-0" to={`/projects/${project.id}`}>
                  {project.name}
                </Link>
              </h2>
              <p className="mt-1 text-sm text-muted">
                {names.get(project.organizationId)} · {scopeLabels[project.generationScope]}
              </p>
              <p className="mt-3 text-xs text-muted">Updated {formatDate(project.updatedAtUtc)}</p>
            </li>
          ))}
        </ul>
      )}
      {projects.data !== undefined && projects.data.totalCount > projects.data.pageSize && (
        <nav aria-label="Project pages" className="flex items-center gap-3">
          <Button variant="secondary" disabled={page === 1} onClick={() => { setPage(page - 1); }}>
            Previous
          </Button>
          <span className="text-sm">
            Page {page} of {Math.ceil(projects.data.totalCount / projects.data.pageSize)}
          </span>
          <Button
            variant="secondary"
            disabled={page * projects.data.pageSize >= projects.data.totalCount}
            onClick={() => { setPage(page + 1); }}
          >
            Next
          </Button>
        </nav>
      )}
    </div>
  );
}
