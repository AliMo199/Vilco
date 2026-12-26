import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { DeleteForm } from "../../components/DeleteForm";
import { Badge, Button, ErrorNotice, Loading, Notice, PageHeading } from "../../components/ui";
import { api } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import { type ActivityEntry, hasRole, type Page, type Project } from "../../lib/types";
import { CodePanel } from "../code/CodePanel";
import { AnalysisPanel } from "../analysis/AnalysisPanel";
import { BlueprintPanel } from "../blueprints/BlueprintPanel";
import { GenerationPanel } from "../generation/GenerationPanel";
import { DesignLibrary } from "../design-assets/DesignLibrary";
import { describeAction, describeKind, describeStatus, formatDate } from "./labels";
import { ProjectForm } from "./ProjectForm";

function Activity({ projectId }: { projectId: string }) {
  const activity = useQuery({
    queryKey: ["activity", projectId],
    queryFn: () => api<Page<ActivityEntry>>("GET", `/projects/${projectId}/activity?pageSize=10`),
  });
  return (
    <section aria-labelledby="activity-heading" className="space-y-3">
      <h2 id="activity-heading" className="text-lg font-semibold">
        Recent activity
      </h2>
      {activity.isPending && <Loading label="Loading activity…" />}
      {activity.isError && <ErrorNotice error={activity.error} onRetry={() => void activity.refetch()} />}
      <ul className="divide-y divide-line text-sm">
        {activity.data?.items.map((entry) => (
          <li key={entry.id} className="flex flex-wrap justify-between gap-x-4 gap-y-1 py-2.5">
            <span>
              {entry.actorName ?? "A former user"} {describeAction(entry.action)}
            </span>
            <time dateTime={entry.occurredAtUtc} className="text-muted">
              {formatDate(entry.occurredAtUtc)}
            </time>
          </li>
        ))}
      </ul>
    </section>
  );
}

function ArchiveButton({ project }: { project: Project }) {
  const client = useQueryClient();
  const [confirming, setConfirming] = useState(false);
  const archive = useMutation({
    mutationFn: () => api<Project>("POST", `/projects/${project.id}/archive`),
    onSuccess: async (archived) => {
      client.setQueryData(["project", project.id], archived);
      await client.invalidateQueries({ queryKey: ["projects"] });
      await client.invalidateQueries({ queryKey: ["activity", project.id] });
    },
  });
  return (
    <div className="space-y-3">
      {archive.isError && <ErrorNotice error={archive.error} />}
      {confirming ? (
        <div className="flex flex-wrap items-center gap-3">
          <p className="text-sm">Archived projects are read-only and cannot be reopened yet. Archive this project?</p>
          <Button variant="danger" disabled={archive.isPending} onClick={() => { archive.mutate(); }}>
            Yes, archive
          </Button>
          <Button variant="secondary" onClick={() => { setConfirming(false); }}>
            Keep project
          </Button>
        </div>
      ) : (
        <Button variant="danger" onClick={() => { setConfirming(true); }}>
          Archive project
        </Button>
      )}
    </div>
  );
}

export function ProjectPage() {
  const { projectId = "" } = useParams();
  const [editing, setEditing] = useState(false);
  const client = useQueryClient();
  const navigate = useNavigate();
  const organizations = useOrganizations();
  const project = useQuery({
    queryKey: ["project", projectId],
    queryFn: () => api<Project>("GET", `/projects/${projectId}`),
    refetchInterval: (query) => (query.state.data?.status === "Processing" ? 1500 : false),
  });

  if (project.isPending) {
    return <Loading label="Loading project…" />;
  }
  if (project.isError) {
    return <ErrorNotice error={project.error} onRetry={() => void project.refetch()} />;
  }

  const current = project.data;
  const role = organizations.data?.find((organization) => organization.id === current.organizationId)?.role;
  const isArchived = current.status === "Archived";
  const canEdit = !isArchived && hasRole(role, "Member");
  const status = describeStatus(current);

  return (
    <div className="space-y-8">
      <div className="space-y-2">
        <Link className="text-sm font-medium text-accent underline underline-offset-2" to="/">
          All projects
        </Link>
        <PageHeading title={current.name}>
          {canEdit && !editing && (
            <Button variant="secondary" onClick={() => { setEditing(true); }}>
              Edit details
            </Button>
          )}
        </PageHeading>
        <div className="flex flex-wrap items-center gap-3 text-sm text-muted">
          <Badge tone={status.tone}>{status.label}</Badge>
          <span>{describeKind(current)}</span>
        </div>
        {current.description !== "" && <p className="max-w-2xl text-sm whitespace-pre-line">{current.description}</p>}
      </div>
      {isArchived && <Notice tone="info">This project is archived. You can view it, but not change it.</Notice>}
      {editing && canEdit && (
        <section aria-label="Edit details" className="space-y-4 rounded-lg border border-line bg-white p-5">
          <ProjectForm
            project={current}
            submitLabel="Save changes"
            save={(values) =>
              api<Project>("PUT", `/projects/${current.id}`, { ...values, rowVersion: current.rowVersion })
            }
            onSaved={() => { setEditing(false); }}
          />
          <Button variant="secondary" onClick={() => { setEditing(false); }}>
            Cancel
          </Button>
        </section>
      )}
      {current.kind === "Code" ? (
        <CodePanel project={current} canEdit={canEdit} canConnect={hasRole(role, "Admin")} />
      ) : (
        <>
          <DesignLibrary projectId={current.id} canEdit={canEdit && current.status !== "Processing"} />
          <AnalysisPanel project={current} canEdit={canEdit} canConnect={hasRole(role, "Admin")} />
          <BlueprintPanel project={current} />
          <GenerationPanel projectId={current.id} />
        </>
      )}
      <Activity projectId={current.id} />
      {hasRole(role, "Admin") && (
        <div className="flex flex-wrap items-start gap-3">
          {!isArchived && <ArchiveButton project={current} />}
          <DeleteForm
            heading={`Delete ${current.name}`}
            buttonLabel="Delete project"
            field={{ name: "name", label: `Type ${current.name} to confirm` }}
            onDelete={(name) => api("POST", `/projects/${current.id}/delete`, { name })}
            onDeleted={async () => {
              await navigate("/");
              await client.invalidateQueries({ queryKey: ["projects"] });
            }}
          >
            <p>
              Its designs, analyses, blueprints and generated applications are removed for everyone. Nobody can bring them
              back. ZIP files that you downloaded are not affected.
            </p>
          </DeleteForm>
        </div>
      )}
    </div>
  );
}
