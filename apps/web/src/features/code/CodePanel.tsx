import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { type SubmitEvent, useId } from "react";
import { Link, useNavigate } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading, Notice, TextArea } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import type { Codebase, CodeChange, CodeVersion, ContentLink, Project } from "../../lib/types";
import { formatDate } from "../projects/labels";
import { changeBadges, checkLabel, statusBadge } from "./labels";

function useRefreshCode(projectId: string) {
  const client = useQueryClient();
  return () =>
    Promise.all(["code", "project", "activity"].map((key) => client.invalidateQueries({ queryKey: [key, projectId] })));
}

function UploadCode({ projectId, isFirst }: { projectId: string; isFirst: boolean }) {
  const inputId = useId();
  const refresh = useRefreshCode(projectId);
  const upload = useMutation({
    mutationFn: (file: File) => {
      const form = new FormData();
      form.append("file", file);
      return api<CodeVersion>("POST", `/projects/${projectId}/code`, form);
    },
    onSuccess: refresh,
  });
  return (
    <div className="space-y-3 rounded-lg border border-dashed border-slate-400 bg-white px-6 py-6">
      <label htmlFor={inputId} className="block text-sm font-medium">
        {isFirst ? "Upload your code as a ZIP file" : "Upload a newer state of your code"}
      </label>
      <p id={`${inputId}-hint`} className="text-sm text-muted">
        Up to 50 MB. Leave out node_modules and built files. Files that can hold passwords, such as .env, stay in the archive,
        but they are never sent to an AI model or run.
      </p>
      <input
        id={inputId}
        type="file"
        accept=".zip,application/zip"
        aria-describedby={`${inputId}-hint`}
        disabled={upload.isPending}
        className="block max-w-full text-sm file:mr-3 file:min-h-10 file:cursor-pointer file:rounded-md file:border-0 file:bg-accent file:px-4 file:font-medium file:text-white"
        onChange={(event) => {
          const file = event.target.files?.[0];
          if (file !== undefined) {
            upload.mutate(file);
          }
          event.target.value = "";
        }}
      />
      {upload.isPending && <p role="status" className="text-sm">Uploading…</p>}
      {upload.isError && <ErrorNotice error={upload.error} />}
    </div>
  );
}

function useDownload(projectId: string, versionId: string) {
  return useMutation({
    mutationFn: () => api<ContentLink>("POST", `/projects/${projectId}/code/versions/${versionId}/download-link`),
    onSuccess: (link) => { window.location.assign(link.url); },
  });
}

function EarlierVersion({ projectId, version }: { projectId: string; version: CodeVersion }) {
  const download = useDownload(projectId, version.id);
  return (
    <li className="space-y-2 py-2">
      <span className="flex flex-wrap items-center justify-between gap-3">
        Version {version.number} · {formatDate(version.createdAtUtc)}
        <Button
          variant="secondary"
          disabled={download.isPending}
          aria-label={`Download version ${version.number}`}
          onClick={() => { download.mutate(); }}
        >
          Download
        </Button>
      </span>
      {download.isError && <ErrorNotice error={download.error} />}
    </li>
  );
}

function CurrentCode({ projectId, version }: { projectId: string; version: CodeVersion }) {
  const download = useDownload(projectId, version.id);
  const { overview, checks } = version;
  return (
    <div className="space-y-4 rounded-lg border border-line bg-white p-5">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="space-y-1">
          <h3 className="font-semibold">
            Version {version.number}
            <span className="font-normal text-muted"> · {version.changeId === null ? "uploaded" : "with an accepted change"}</span>
          </h3>
          <p className="text-sm text-muted">
            {overview?.files} files ·{" "}
            {overview?.languages.map((language) => `${language.name} ${language.files}`).join(", ") || "no known language"}
          </p>
        </div>
        <Button variant="secondary" disabled={download.isPending} onClick={() => { download.mutate(); }}>
          Download ZIP
        </Button>
      </div>
      {download.isError && <ErrorNotice error={download.error} />}
      <div className="space-y-2 text-sm">
        <h4 className="font-medium">Checks of your project</h4>
        {overview?.noChecksReason != null && <p className="text-muted">{overview.noChecksReason}</p>}
        {checks?.failureMessage != null && <p className="text-muted">The checks did not run. {checks.failureMessage}</p>}
        {checks !== null && checks.checks.length > 0 && (
          <ul className="flex flex-wrap gap-x-5 gap-y-2">
            {checks.checks.map((check) => (
              <li key={`${check.directory}/${check.name}`} className="flex items-center gap-2">
                {checkLabel(check)} <Badge tone={statusBadge(check.status).tone}>{statusBadge(check.status).label}</Badge>
              </li>
            ))}
          </ul>
        )}
      </div>
      {overview !== null && overview.withheld.length > 0 && (
        <details className="text-sm">
          <summary className="cursor-pointer">
            {overview.withheld.length === 1 ? "1 file is" : `${overview.withheld.length} files are`} kept away from AI models
          </summary>
          <ul className="mt-2 list-disc pl-5">
            {overview.withheld.map((path) => (
              <li key={path} className="break-all">
                {path}
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  );
}

function AskForChange({ project, code, canConnect }: { project: Project; code: Codebase; canConnect: boolean }) {
  const navigate = useNavigate();
  const refresh = useRefreshCode(project.id);
  const start = useMutation({
    mutationFn: (values: { request: string; mayChangeTests: boolean }) =>
      api<CodeChange>("POST", `/projects/${project.id}/code/changes`, values),
    onSuccess: async (change) => {
      void refresh();
      await navigate(`/projects/${project.id}/changes/${change.id}`);
    },
  });
  if (code.ai === null) {
    return (
      <Notice tone="info">
        <p>Changing code needs an AI model. It can run on your own computer.</p>
        {canConnect ? (
          <Link className={`${buttonClass()} mt-3`} to={`/organizations/${project.organizationId}/ai`}>
            Connect an AI model
          </Link>
        ) : (
          <p className="mt-2 font-medium">Ask an organization admin to connect one.</p>
        )}
      </Notice>
    );
  }

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    start.mutate({ request: form.get("request") as string, mayChangeTests: form.get("mayChangeTests") === "on" });
  }

  const error = start.error instanceof ApiError ? start.error.fieldErrors.request : undefined;
  return (
    <form className="space-y-4 rounded-lg border border-line bg-white p-5" onSubmit={submit}>
      <TextArea
        label="What should change?"
        name="request"
        required
        maxLength={4000}
        rows={4}
        hint="Describe one change, as you would to a colleague. Smaller changes work better."
        error={error}
      />
      <label className="flex items-start gap-3 text-sm">
        <input type="checkbox" name="mayChangeTests" className="mt-0.5 size-4" />
        <span>
          Existing tests may change
          <span className="block text-muted">Needed when the change makes a test wrong. Otherwise tests stay as they are.</span>
        </span>
      </label>
      <p className="text-sm text-muted">
        The files that matter for the change are sent to {code.ai.model} at {code.ai.host}. You review every line before it
        becomes part of your code.
      </p>
      {start.isError && error === undefined && <ErrorNotice error={start.error} />}
      <Button type="submit" disabled={start.isPending}>
        {start.isPending ? "Starting…" : "Propose a change"}
      </Button>
    </form>
  );
}

export function CodePanel({ project, canEdit, canConnect }: { project: Project; canEdit: boolean; canConnect: boolean }) {
  const isBusy = project.status === "Processing";
  const code = useQuery({
    // The state is part of the key, so that finished work shows at once.
    queryKey: ["code", project.id, project.status],
    queryFn: () => api<Codebase>("GET", `/projects/${project.id}/code`),
    refetchInterval: isBusy ? 2000 : false,
  });
  if (code.isPending) {
    return <Loading label="Loading code…" />;
  }
  if (code.isError) {
    return <ErrorNotice error={code.error} onRetry={() => void code.refetch()} />;
  }

  const { current, versions, changes } = code.data;
  const [latest] = versions;
  const earlier = versions.filter((version) => version.status === "Ready" && version.id !== current?.id);
  const running = changes.find((change) => change.status === "Running");
  return (
    <>
      <section aria-labelledby="code-heading" className="space-y-4">
        <h2 id="code-heading" className="text-lg font-semibold">
          Your code
        </h2>
        {latest?.status === "Checking" && (
          <p role="status" className="rounded-lg border border-line bg-white p-5 text-sm">
            Reading your code and running its checks. This can take a few minutes. You can leave this page.
          </p>
        )}
        {latest?.status === "Rejected" && <Notice tone="error">{latest.failureSummary}</Notice>}
        {current !== null && <CurrentCode projectId={project.id} version={current} />}
        {current !== null && earlier.length > 0 && (
          <details className="rounded-lg border border-line bg-white p-4 text-sm">
            <summary className="cursor-pointer font-medium">Earlier versions</summary>
            <p className="mt-2 text-muted">To go back, download a version and upload it again.</p>
            <ul className="mt-2 divide-y divide-line">
              {earlier.map((version) => (
                <EarlierVersion key={version.id} projectId={project.id} version={version} />
              ))}
            </ul>
          </details>
        )}
        {canEdit && !isBusy && <UploadCode projectId={project.id} isFirst={current === null} />}
      </section>
      {current !== null && (
        <section aria-labelledby="changes-heading" className="space-y-4">
          <h2 id="changes-heading" className="text-lg font-semibold">
            Changes
          </h2>
          {canEdit && !isBusy && <AskForChange project={project} code={code.data} canConnect={canConnect} />}
          {running !== undefined && <p role="status" className="text-sm">A change is being made.</p>}
          {changes.length > 0 && (
            <ul className="divide-y divide-line rounded-lg border border-line bg-white text-sm">
              {changes.map((change) => (
                <li key={change.id} className="flex flex-wrap items-center justify-between gap-3 p-4">
                  <div className="min-w-0 space-y-1">
                    <p className="flex flex-wrap items-center gap-2">
                      <Badge tone={changeBadges[change.status].tone}>{changeBadges[change.status].label}</Badge>
                      <span className="text-muted">{formatDate(change.createdAtUtc)}</span>
                    </p>
                    <p className="line-clamp-2 break-words">{change.request}</p>
                  </div>
                  <Link className={buttonClass("secondary")} to={`/projects/${project.id}/changes/${change.id}`}>
                    {change.status === "Proposed" ? "Review" : "Open"}
                  </Link>
                </li>
              ))}
            </ul>
          )}
        </section>
      )}
    </>
  );
}
