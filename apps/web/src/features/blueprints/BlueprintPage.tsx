import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading, Notice, PageHeading, SelectField, TextArea, TextField } from "../../components/ui";
import { api } from "../../lib/api";
import type {
  BlueprintChange,
  BlueprintDetail,
  BlueprintDocument,
  BlueprintEdit,
  BlueprintEntity,
  BlueprintVersion,
  Generation,
} from "../../lib/types";
import { typeLabel } from "../analysis/labels";
import { formatDate } from "../projects/labels";
import { useProject } from "../projects/useProject";
import { actions, addEntity, changeEntity, removeEntity, setAccess, toEdit, toggleOperation } from "./edit";

export const versionBadges = {
  Draft: { label: "Draft", tone: "active" },
  Approved: { label: "Approved", tone: "good" },
  Discarded: { label: "Replaced", tone: "neutral" },
} as const;

const kinds = {
  web_app: "Web app",
  website: "Website",
  dashboard: "Dashboard",
  ecommerce: "Online shop",
  internal_tool: "Internal tool",
  unknown: "Not decided",
};
const scopes = { fullstack: "Full stack", ui: "User interface only", backend: "Backend only" };
const fieldTypes = {
  string: "Short text",
  text: "Long text",
  integer: "Whole number",
  decimal: "Decimal number",
  boolean: "Yes or no",
  date: "Date",
  datetime: "Date and time",
  email: "Email address",
  url: "Web address",
};
const accessLevels = {
  anonymous: "Anyone, without signing in",
  authenticated: "Anyone signed in",
  owner: "Only the person who created it",
};

const sectionLabels: Record<string, string> = {
  application: "application details",
  target: "what to generate",
  sources: "design file",
  designSystem: "design tokens",
  screens: "screen",
  components: "element",
  routes: "screen address",
  interactions: "control action",
  requirements: "requirement",
  entities: "record",
  operations: "record access",
  modules: "module",
  unresolved: "open point",
};

function Options({ values }: { values: Record<string, string> }) {
  return Object.entries(values).map(([value, label]) => (
    <option key={value} value={value}>
      {label}
    </option>
  ));
}

type Change = (update: (edit: BlueprintEdit) => BlueprintEdit) => void;

function EntityEditor({ entity, edit, onChange }: { entity: BlueprintEntity; edit: BlueprintEdit; onChange: Change }) {
  const operations = edit.api.operations.filter((operation) => operation.entityId === entity.id);
  const change = (update: (entity: BlueprintEntity) => BlueprintEntity) => {
    onChange((current) => changeEntity(current, entity.id, update));
  };
  const changeField = (index: number, values: Partial<BlueprintEntity["fields"][number]>) => {
    change((current) => ({
      ...current,
      fields: current.fields.map((field, position) => (position === index ? { ...field, ...values } : field)),
    }));
  };

  return (
    <li className="space-y-4 rounded-lg border border-line bg-white p-5">
      <fieldset className="space-y-4">
        <legend className="font-semibold">{entity.label}</legend>
        <div className="grid gap-4 sm:grid-cols-2">
          <TextField
            label="Label"
            maxLength={200}
            value={entity.label}
            onChange={(event) => { change((current) => ({ ...current, label: event.target.value })); }}
          />
          <TextField
            label="Name in code"
            maxLength={60}
            value={entity.name}
            onChange={(event) => { change((current) => ({ ...current, name: event.target.value })); }}
          />
        </div>
        <ul className="space-y-3">
          {entity.fields.map((field, index) => (
            // Fields have no ID, and their names change while typing.
            <li key={index}>
              <fieldset className="grid items-end gap-3 rounded-md bg-paper p-3 sm:grid-cols-2 lg:grid-cols-[1fr_1fr_1fr_auto_auto]">
                <legend className="sr-only">Field {field.label}</legend>
                <TextField
                  label="Field label"
                  maxLength={200}
                  value={field.label}
                  onChange={(event) => { changeField(index, { label: event.target.value }); }}
                />
                <TextField
                  label="Field name in code"
                  maxLength={60}
                  value={field.name}
                  onChange={(event) => { changeField(index, { name: event.target.value }); }}
                />
                <SelectField
                  label="Type"
                  value={field.type}
                  onChange={(event) => { changeField(index, { type: event.target.value }); }}
                >
                  <Options values={fieldTypes} />
                </SelectField>
                <label className="flex min-h-10 items-center gap-2 text-sm">
                  <input
                    type="checkbox"
                    className="size-4"
                    checked={field.required}
                    onChange={(event) => { changeField(index, { required: event.target.checked }); }}
                  />
                  Required
                </label>
                <Button
                  variant="danger"
                  aria-label={`Remove field ${field.label}`}
                  onClick={() => {
                    change((current) => ({ ...current, fields: current.fields.filter((_, position) => position !== index) }));
                  }}
                >
                  Remove
                </Button>
              </fieldset>
            </li>
          ))}
        </ul>
        <Button
          variant="secondary"
          onClick={() => {
            change((current) => ({
              ...current,
              fields: [...current.fields, { name: `field${current.fields.length + 1}`, label: "New field", type: "string", required: false }],
            }));
          }}
        >
          Add field
        </Button>
        <fieldset className="space-y-2">
          <legend className="text-sm font-medium">What the application can do with it</legend>
          <div className="flex flex-wrap gap-x-5 gap-y-1">
            {Object.entries(actions).map(([action, { label }]) => (
              <label key={action} className="flex min-h-10 items-center gap-2 text-sm">
                <input
                  type="checkbox"
                  className="size-4"
                  checked={operations.some((operation) => operation.action === action)}
                  onChange={() => { onChange((current) => toggleOperation(current, entity, action)); }}
                />
                {label}
              </label>
            ))}
          </div>
        </fieldset>
        <div className="flex flex-wrap items-end justify-between gap-4">
          <SelectField
            label="Who may use it"
            value={operations[0]?.access ?? "authenticated"}
            disabled={operations.length === 0}
            onChange={(event) => { onChange((current) => setAccess(current, entity.id, event.target.value)); }}
          >
            <Options values={accessLevels} />
          </SelectField>
          <Button variant="danger" onClick={() => { onChange((current) => removeEntity(current, entity.id)); }}>
            Remove {entity.label}
          </Button>
        </div>
      </fieldset>
    </li>
  );
}

function Editor({ document, edit, onChange }: { document: BlueprintDocument; edit: BlueprintEdit; onChange: Change }) {
  const setApplication = (values: Partial<BlueprintEdit["application"]>) => {
    onChange((current) => ({ ...current, application: { ...current.application, ...values } }));
  };
  return (
    <div className="space-y-8">
      <section aria-labelledby="application-heading" className="max-w-xl space-y-4">
        <h2 id="application-heading" className="text-lg font-semibold">
          Application
        </h2>
        <TextField
          label="Application name"
          maxLength={200}
          value={edit.application.name}
          onChange={(event) => { setApplication({ name: event.target.value }); }}
        />
        <TextArea
          label="Description"
          maxLength={2000}
          value={edit.application.description}
          onChange={(event) => { setApplication({ description: event.target.value }); }}
        />
        <div className="grid gap-4 sm:grid-cols-2">
          <SelectField
            label="Kind"
            value={edit.application.kind}
            onChange={(event) => { setApplication({ kind: event.target.value }); }}
          >
            <Options values={kinds} />
          </SelectField>
          <SelectField
            label="What to generate"
            hint="React, ASP.NET Core and SQL Server"
            value={edit.scope}
            onChange={(event) => { onChange((current) => ({ ...current, scope: event.target.value })); }}
          >
            <Options values={scopes} />
          </SelectField>
        </div>
      </section>
      <section aria-labelledby="addresses-heading" className="max-w-xl space-y-4">
        <h2 id="addresses-heading" className="text-lg font-semibold">
          Screen addresses
        </h2>
        {edit.routes.map((route) => (
          <TextField
            key={route.screenId}
            label={document.screens.find((screen) => screen.id === route.screenId)?.name ?? "Screen"}
            value={route.path}
            maxLength={200}
            onChange={(event) => {
              onChange((current) => ({
                ...current,
                routes: current.routes.map((item) =>
                  item.screenId === route.screenId ? { ...item, path: event.target.value } : item,
                ),
              }));
            }}
          />
        ))}
      </section>
      <section aria-labelledby="data-heading" className="space-y-4">
        <h2 id="data-heading" className="text-lg font-semibold">
          Data
        </h2>
        {edit.dataModel.entities.length === 0 && <p className="text-sm text-muted">This application stores nothing yet.</p>}
        <ul className="space-y-4">
          {edit.dataModel.entities.map((entity) => (
            <EntityEditor key={entity.id} entity={entity} edit={edit} onChange={onChange} />
          ))}
        </ul>
        <Button variant="secondary" onClick={() => { onChange(addEntity); }}>
          Add a kind of record
        </Button>
      </section>
    </div>
  );
}

function Behavior({ document }: { document: BlueprintDocument }) {
  const componentName = (id: string) => document.components.find((component) => component.id === id)?.name ?? "A control";
  const targetName = (id: string) =>
    document.screens.find((screen) => screen.id === id)?.name ??
    document.dataModel.entities.find((entity) => entity.id === id)?.label ??
    id;
  return (
    <section aria-labelledby="behavior-heading" className="space-y-3">
      <h2 id="behavior-heading" className="text-lg font-semibold">
        What controls do
      </h2>
      {document.interactions.length === 0 ? (
        <p className="text-sm text-muted">No control has a confirmed action.</p>
      ) : (
        <ul className="divide-y divide-line rounded-lg border border-line bg-white text-sm">
          {document.interactions.map((interaction) => (
            <li key={interaction.id} className="flex flex-wrap justify-between gap-3 p-3">
              <span className="font-medium">{componentName(interaction.sourceComponentId)}</span>
              <span>
                {interaction.confirmationStatus === "accepted"
                  ? `${typeLabel(interaction.actionType)}${interaction.targetId === null ? "" : `: ${targetName(interaction.targetId)}`}`
                  : "Not decided"}
              </span>
            </li>
          ))}
        </ul>
      )}
      <p className="text-sm text-muted">These come from your answers. To change them, answer the questions again and rebuild.</p>
    </section>
  );
}

function Comparison({ projectId, version, versions }: {
  projectId: string;
  version: BlueprintVersion;
  versions: BlueprintVersion[];
}) {
  const others = versions.filter((candidate) => candidate.id !== version.id);
  const [againstId, setAgainstId] = useState("");
  const changes = useQuery({
    queryKey: ["blueprint-changes", version.id, version.contentHash, againstId],
    queryFn: () =>
      api<BlueprintChange[]>("GET", `/projects/${projectId}/blueprints/${version.id}/changes?against=${againstId}`),
    enabled: againstId !== "",
  });
  if (others.length === 0) {
    return null;
  }
  return (
    <section aria-labelledby="compare-heading" className="space-y-3">
      <h2 id="compare-heading" className="text-lg font-semibold">
        Compare
      </h2>
      <div className="max-w-xs">
        <SelectField label="Show what changed since" value={againstId} onChange={(event) => { setAgainstId(event.target.value); }}>
          <option value="">Choose a version</option>
          {others.map((other) => (
            <option key={other.id} value={other.id}>
              Version {other.versionNumber} ({versionBadges[other.status].label.toLowerCase()})
            </option>
          ))}
        </SelectField>
      </div>
      {changes.isError && <ErrorNotice error={changes.error} />}
      {changes.data?.length === 0 && <p className="text-sm">These versions are the same.</p>}
      <ul className="space-y-1 text-sm">
        {changes.data?.map((change, index) => (
          <li key={index}>
            <span className="font-medium">{change.kind}</span> {sectionLabels[change.section] ?? change.section}
            {change.label !== change.section && `: ${change.label}`}
            {change.fields.length > 0 && <span className="text-muted"> ({change.fields.join(", ")})</span>}
          </li>
        ))}
      </ul>
    </section>
  );
}

function BlueprintEditor({ projectId, detail, canEdit }: { projectId: string; detail: BlueprintDetail; canEdit: boolean }) {
  // What the user is looking at. A background refresh must not swap it, or saving and approving
  // could apply to content they never saw. The server refuses if this is no longer the latest.
  const [shown, setShown] = useState(detail);
  const { version, document, issues, isOutdated } = shown;
  const url = `/projects/${projectId}/blueprints/${version.id}`;
  const client = useQueryClient();
  const navigate = useNavigate();
  const [edit, setEdit] = useState(() => toEdit(document));
  const isDraft = version.status === "Draft";
  const editable = canEdit && isDraft;
  const isChanged = JSON.stringify(edit) !== JSON.stringify(toEdit(document));
  const errors = issues.filter((issue) => issue.severity === "Error");
  const warnings = issues.filter((issue) => issue.severity === "Warning");
  const versions = useQuery({
    queryKey: ["blueprints", projectId],
    queryFn: () => api<BlueprintVersion[]>("GET", `/projects/${projectId}/blueprints`),
  });

  const accept = async (saved: BlueprintDetail) => {
    if (saved.version.id === version.id) {
      setShown(saved);
      setEdit(toEdit(saved.document));
    }
    client.setQueryData(["blueprint", saved.version.id], saved);
    await Promise.all(
      ["project", "blueprints", "activity"].map((key) => client.invalidateQueries({ queryKey: [key, projectId] })),
    );
  };
  const save = useMutation({
    mutationFn: () => api<BlueprintDetail>("PUT", url, { edit, rowVersion: version.rowVersion }),
    onSuccess: accept,
  });
  const approve = useMutation({
    mutationFn: () => api<BlueprintDetail>("POST", `${url}/approve`, { contentHash: version.contentHash }),
    onSuccess: accept,
  });
  const revise = useMutation({
    mutationFn: () => api<BlueprintDetail>("POST", `${url}/revise`),
    onSuccess: async (created) => {
      await accept(created);
      await navigate(`/projects/${projectId}/blueprints/${created.version.id}`);
    },
  });
  const generate = useMutation({
    mutationFn: () =>
      api<Generation>("POST", `/projects/${projectId}/generation-jobs`, { blueprintVersionId: version.id }),
    onSuccess: async (started) => {
      await client.invalidateQueries({ queryKey: ["generations", projectId] });
      await navigate(`/projects/${projectId}/generations/${started.id}`);
    },
  });
  const failure = save.error ?? approve.error ?? revise.error ?? generate.error;
  const isBusy = save.isPending || approve.isPending || revise.isPending || generate.isPending;

  return (
    <div className="space-y-8">
      {isOutdated && (
        <Notice tone="info">There is a newer design analysis. Build the blueprint again to include it.</Notice>
      )}
      {version.status === "Approved" && (
        <Notice tone="success">
          Approved by {version.approvedByName ?? "a former user"} on {formatDate(version.approvedAtUtc ?? version.updatedAtUtc)}. This version cannot change.
        </Notice>
      )}
      {version.status === "Discarded" && <Notice tone="info">A newer draft replaced this version.</Notice>}
      {errors.length > 0 && (
        <section aria-labelledby="problems-heading" className="space-y-2 rounded-md border border-red-300 bg-red-50 p-4 text-sm text-red-900">
          <h2 id="problems-heading" className="font-semibold">
            Fix before approving
          </h2>
          <ul className="list-disc space-y-1 pl-5">
            {errors.map((issue, index) => (
              <li key={index}>{issue.message}</li>
            ))}
          </ul>
        </section>
      )}
      {warnings.length > 0 && (
        <section aria-labelledby="notes-heading" className="space-y-2 rounded-md border border-amber-400 bg-amber-50 p-4 text-sm text-amber-950">
          <h2 id="notes-heading" className="font-semibold">
            Good to know
          </h2>
          <ul className="list-disc space-y-1 pl-5">
            {warnings.map((issue, index) => (
              <li key={index}>{issue.message}</li>
            ))}
          </ul>
        </section>
      )}
      <fieldset disabled={!editable || isBusy}>
        <legend className="sr-only">Blueprint content</legend>
        <Editor document={document} edit={edit} onChange={setEdit} />
      </fieldset>
      <Behavior document={document} />
      <Comparison projectId={projectId} version={version} versions={versions.data ?? []} />
      {failure !== null && <ErrorNotice error={failure} />}
      {canEdit && (
        <div className="flex flex-wrap items-center gap-3 border-t border-line pt-6">
          {isDraft ? (
            <>
              <Button variant={isChanged ? "primary" : "secondary"} disabled={!isChanged || isBusy} onClick={() => { save.mutate(); }}>
                Save draft
              </Button>
              <Button disabled={isChanged || errors.length > 0 || isBusy} onClick={() => { approve.mutate(); }}>
                Approve version {version.versionNumber}
              </Button>
              <p className="text-sm text-muted">
                {isChanged
                  ? "Save your changes to check them again."
                  : errors.length > 0
                    ? "Fix the problems listed above first."
                    : "Approving locks this version. You can still create a new draft from it."}
              </p>
            </>
          ) : (
            <>
              {version.status === "Approved" && (
                <Button disabled={isBusy} onClick={() => { generate.mutate(); }}>
                  {generate.isPending ? "Starting…" : "Generate application"}
                </Button>
              )}
              <Button variant="secondary" disabled={isBusy} onClick={() => { revise.mutate(); }}>
                Create a new draft from this version
              </Button>
              {version.status === "Approved" && document.target.scope === "fullstack" && (
                <p className="text-sm text-muted">Vilco generates the user interface for now. The backend comes later.</p>
              )}
            </>
          )}
        </div>
      )}
    </div>
  );
}

export function BlueprintPage() {
  const { projectId = "", versionId = "" } = useParams();
  const { project, error, canEdit, isLoading } = useProject(projectId);
  const detail = useQuery({
    queryKey: ["blueprint", versionId],
    queryFn: () => api<BlueprintDetail>("GET", `/projects/${projectId}/blueprints/${versionId}`),
  });
  if (error !== null || detail.isError) {
    return <ErrorNotice error={error ?? detail.error} />;
  }
  if (isLoading || project === undefined || detail.data === undefined) {
    return <Loading label="Loading blueprint…" />;
  }

  const { version } = detail.data;
  return (
    <div className="space-y-6">
      <div className="space-y-2">
        <Link className="text-sm font-medium text-accent underline underline-offset-2" to={`/projects/${projectId}`}>
          {project.name}
        </Link>
        <PageHeading title={`Blueprint version ${version.versionNumber}`}>
          <Badge tone={versionBadges[version.status].tone}>{versionBadges[version.status].label}</Badge>
        </PageHeading>
        <p className="max-w-2xl text-sm text-muted">
          The blueprint is the plan your application will be generated from. Check it carefully before approving.
        </p>
        <Link className={buttonClass("secondary")} to={`/projects/${projectId}/questions`}>
          Back to questions
        </Link>
      </div>
      <BlueprintEditor key={version.id} projectId={projectId} detail={detail.data} canEdit={canEdit} />
    </div>
  );
}
