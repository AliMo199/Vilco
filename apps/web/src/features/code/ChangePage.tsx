import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect } from "react";
import { Link, useParams } from "react-router";
import { Badge, Button, ErrorNotice, Loading, Notice, PageHeading } from "../../components/ui";
import { api } from "../../lib/api";
import type { CodeChange, CodeChangeDetail, CodeVersion, ContentLink, DiffFile } from "../../lib/types";
import { useProject } from "../projects/useProject";
import { changeBadges, checkLabel, statusBadge } from "./labels";

function Progress({ change, canEdit }: { change: CodeChange; canEdit: boolean }) {
  const client = useQueryClient();
  const cancel = useMutation({
    mutationFn: () => api("POST", `/code-changes/${change.id}/cancel`),
    onSettled: () => client.invalidateQueries({ queryKey: ["code-change", change.id] }),
  });
  return (
    <section aria-label="Progress" className="space-y-3 rounded-lg border border-line bg-white p-5">
      <p role="status" className="font-medium">
        {change.stage === "Writing"
          ? change.attempt === 1
            ? `${change.model} reads your code and writes the change`
            : `${change.model} corrects its change, because a check failed (try ${change.attempt} of 3)`
          : "Running the checks of your project with the change"}
      </p>
      <p className="text-sm text-muted">
        This can take a few minutes, longer with a model on your own computer. You can leave this page.
      </p>
      {cancel.isError && <ErrorNotice error={cancel.error} />}
      {canEdit && (
        <Button variant="secondary" disabled={cancel.isPending} onClick={() => { cancel.mutate(); }}>
          Cancel
        </Button>
      )}
    </section>
  );
}

function Checks({ detail }: { detail: CodeChangeDetail }) {
  const before = detail.before?.checks ?? [];
  const after = detail.after?.checks ?? [];
  const names = [...new Map([...before, ...after].map((check) => [`${check.directory}/${check.name}`, check])).values()];
  const find = (checks: typeof before, name: string, directory: string) =>
    checks.find((check) => check.name === name && check.directory === directory);
  return (
    <section aria-labelledby="change-checks-heading" className="space-y-3">
      <h2 id="change-checks-heading" className="text-lg font-semibold">
        Checks before and after
      </h2>
      {detail.noChecksReason !== null && <Notice tone="info">{detail.noChecksReason}</Notice>}
      {detail.after?.failureMessage != null && <Notice tone="error">{detail.after.failureMessage}</Notice>}
      {names.length > 0 && (
        <div className="overflow-x-auto rounded-lg border border-line bg-white">
          <table className="w-full text-left text-sm">
            <thead>
              <tr className="border-b border-line">
                <th scope="col" className="p-3 font-medium">Check</th>
                <th scope="col" className="p-3 font-medium">Before</th>
                <th scope="col" className="p-3 font-medium">After</th>
              </tr>
            </thead>
            <tbody>
              {names.map(({ name, directory }) => {
                const old = find(before, name, directory);
                const current = find(after, name, directory);
                return (
                  <tr key={`${directory}/${name}`} className="border-b border-line align-top last:border-0">
                    <th scope="row" className="p-3 font-normal">{checkLabel({ name, directory })}</th>
                    <td className="p-3">
                      <Badge tone={statusBadge(old?.status).tone}>{statusBadge(old?.status).label}</Badge>
                    </td>
                    <td className="space-y-2 p-3">
                      <Badge tone={statusBadge(current?.status).tone}>{statusBadge(current?.status).label}</Badge>
                      {current?.status === "failed" && current.log !== "" && (
                        <details>
                          <summary className="cursor-pointer">Details</summary>
                          <pre tabIndex={0} aria-label={`Output of ${checkLabel(current)}`} className="mt-2 max-h-80 max-w-xl overflow-auto rounded-md bg-slate-900 p-3 text-xs text-slate-100">
                            {current.log}
                          </pre>
                        </details>
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

const kindLabels = { added: "New file", modified: "Changed", deleted: "Deleted" } as const;
const lineStyles = {
  Same: { className: "", sign: " ", label: "" },
  Added: { className: "bg-emerald-50", sign: "+", label: "Added: " },
  Removed: { className: "bg-red-50", sign: "-", label: "Removed: " },
} as const;

function FileDiff({ file }: { file: DiffFile }) {
  return (
    <details open className="rounded-lg border border-line bg-white">
      <summary className="flex cursor-pointer flex-wrap items-center gap-x-3 gap-y-1 p-3 text-sm">
        <span className="font-mono font-medium break-all">{file.path}</span>
        <span className="text-muted">
          {kindLabels[file.kind]}, {file.added} added, {file.removed} removed
        </span>
        {file.isTest && <Badge tone="neutral">Test</Badge>}
      </summary>
      <div tabIndex={0} role="region" aria-label={`Changes in ${file.path}`} className="overflow-x-auto border-t border-line">
        {file.hunks.map((hunk, index) => {
          let oldLine = hunk.oldStart;
          let newLine = hunk.newStart;
          return (
            <table key={index} className="w-full border-b border-line font-mono text-xs last:border-0">
              <tbody>
                {hunk.lines.map((line, number) => {
                  const style = lineStyles[line.kind];
                  const shownOld = line.kind === "Added" ? "" : oldLine++;
                  const shownNew = line.kind === "Removed" ? "" : newLine++;
                  return (
                    <tr key={number} className={style.className}>
                      <td className="w-12 px-2 text-right text-muted select-none">{shownOld}</td>
                      <td className="w-12 px-2 text-right text-muted select-none">{shownNew}</td>
                      <td className="px-2 whitespace-pre">
                        <span className="sr-only">{style.label}</span>
                        <span aria-hidden="true" className="select-none">{style.sign} </span>
                        {line.text}
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          );
        })}
      </div>
    </details>
  );
}

function Decision({ detail, projectId }: { detail: CodeChangeDetail; projectId: string }) {
  const { change, canAccept } = detail;
  const client = useQueryClient();
  const refresh = () =>
    Promise.all([
      client.invalidateQueries({ queryKey: ["code-change", change.id] }),
      ...["code", "activity"].map((key) => client.invalidateQueries({ queryKey: [key, projectId] })),
    ]);
  const accept = useMutation({
    mutationFn: () => api<CodeVersion>("POST", `/code-changes/${change.id}/accept`),
    onSettled: refresh,
  });
  const discard = useMutation({
    mutationFn: () => api("POST", `/code-changes/${change.id}/discard`),
    onSettled: refresh,
  });
  const isPending = accept.isPending || discard.isPending;
  return (
    <section aria-label="Your decision" className="space-y-3 rounded-lg border border-line bg-white p-5">
      <p className="text-sm">
        {canAccept
          ? "Read the changes below. Nothing is part of your code until you accept it, and the version before stays available."
          : "Your code has changed since this proposal, so it cannot be accepted any more. Ask for the change again."}
      </p>
      {accept.isError && <ErrorNotice error={accept.error} />}
      {discard.isError && <ErrorNotice error={discard.error} />}
      <div className="flex flex-wrap gap-3">
        {canAccept && (
          <Button disabled={isPending} onClick={() => { accept.mutate(); }}>
            Accept the change
          </Button>
        )}
        <Button variant="secondary" disabled={isPending} onClick={() => { discard.mutate(); }}>
          Discard
        </Button>
      </div>
    </section>
  );
}

export function ChangePage() {
  const { projectId = "", changeId = "" } = useParams();
  const client = useQueryClient();
  const { project, error, canEdit } = useProject(projectId);
  const detail = useQuery({
    queryKey: ["code-change", changeId],
    queryFn: () => api<CodeChangeDetail>("GET", `/code-changes/${changeId}`),
    refetchInterval: (query) => (query.state.data?.change.status === "Running" ? 1500 : false),
  });
  const patch = useMutation({
    mutationFn: () => api<ContentLink>("POST", `/code-changes/${changeId}/patch-link`),
    onSuccess: (link) => { window.location.assign(link.url); },
  });
  const status = detail.data?.change.status;
  useEffect(() => {
    if (status !== undefined && status !== "Running") {
      void client.invalidateQueries({ queryKey: ["project", projectId] });
      void client.invalidateQueries({ queryKey: ["code", projectId] });
    }
  }, [client, projectId, status]);

  if (error !== null || detail.isError) {
    return <ErrorNotice error={error ?? detail.error} onRetry={() => void detail.refetch()} />;
  }
  if (project === undefined || detail.data === undefined) {
    return <Loading label="Loading change…" />;
  }

  const { change, files, suppressions, estimatedCostUsd } = detail.data;
  return (
    <div className="space-y-8">
      <div className="space-y-2">
        <Link className="text-sm font-medium text-accent underline underline-offset-2" to={`/projects/${projectId}`}>
          {project.name}
        </Link>
        <PageHeading title="Change to your code">
          <Badge tone={changeBadges[change.status].tone}>{changeBadges[change.status].label}</Badge>
        </PageHeading>
        <blockquote className="max-w-3xl border-l-4 border-line pl-4 whitespace-pre-line break-words">{change.request}</blockquote>
        <p className="text-sm text-muted">
          Based on version {change.baseVersionNumber} · {change.model}
          {estimatedCostUsd > 0 && ` · about $${estimatedCostUsd.toFixed(2)}`}
        </p>
      </div>
      {change.status === "Running" && <Progress change={change} canEdit={canEdit} />}
      {change.status === "Failed" && <Notice tone="error">{change.failureSummary}</Notice>}
      {change.status === "Accepted" && (
        <Notice tone="success">This change is part of your code. Download the new version on the project page.</Notice>
      )}
      {change.madeChecksWorse === true && (
        <Notice tone="error">
          A check that passed before fails with this change, and the model could not repair it. Accept it only if you will do
          that yourself.
        </Notice>
      )}
      {suppressions.length > 0 && (
        <Notice tone="error">
          <p>The change switches off a check. Make sure that this is right:</p>
          <ul className="mt-1 font-mono text-xs">
            {suppressions.map((line) => (
              <li key={line} className="break-all">{line}</li>
            ))}
          </ul>
        </Notice>
      )}
      {change.status === "Proposed" && canEdit && <Decision detail={detail.data} projectId={projectId} />}
      {files.length > 0 && (
        <>
          {change.summary !== null && change.summary !== "" && (
            <section aria-labelledby="summary-heading" className="space-y-2">
              <h2 id="summary-heading" className="text-lg font-semibold">What the model says</h2>
              <p className="max-w-3xl text-sm whitespace-pre-line">{change.summary}</p>
              <p className="text-sm text-muted">Models can be wrong about their own work, and passing checks do not prove that a change does what you asked. Read the
                lines below.</p>
            </section>
          )}
          <Checks detail={detail.data} />
          <section aria-labelledby="files-heading" className="space-y-3">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <h2 id="files-heading" className="text-lg font-semibold">
                {files.length === 1 ? "1 file" : `${files.length} files`}
              </h2>
              <Button variant="secondary" disabled={patch.isPending} onClick={() => { patch.mutate(); }}>
                Download as a Git patch
              </Button>
            </div>
            {patch.isError && <ErrorNotice error={patch.error} />}
            {files.map((file) => (
              <FileDiff key={file.path} file={file} />
            ))}
          </section>
        </>
      )}
    </div>
  );
}
