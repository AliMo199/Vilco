import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading, Notice } from "../../components/ui";
import { api } from "../../lib/api";
import type {
  AnalysisMode,
  AnalysisOptions,
  AnalysisRun,
  AnalysisRunSummary,
  Page,
  Project,
} from "../../lib/types";
import { formatDate } from "../projects/labels";
import { providerName } from "./labels";

function useRefreshAnalysis(projectId: string) {
  const client = useQueryClient();
  return () =>
    Promise.all(
      ["runs", "project", "activity", "analysis-options"].map((key) =>
        client.invalidateQueries({ queryKey: [key, projectId] }),
      ),
    );
}

function Consent({ project, provider, canAllow }: { project: Project; provider: string; canAllow: boolean }) {
  const refresh = useRefreshAnalysis(project.id);
  const allow = useMutation({
    mutationFn: () => api("PUT", `/organizations/${project.organizationId}/ai-consent`, { provider }),
    onSuccess: refresh,
  });
  const name = providerName(provider);
  return (
    <Notice tone="info">
      <p className="font-medium">{name} is outside Vilco</p>
      <p className="mt-1">
        Your screens and the text in them would be sent to {name} for analysis. Do not send screens that show personal
        or confidential data. This permission covers every project in the organization, and an admin can withdraw it
        here.
      </p>
      {allow.isError && <p className="mt-2 text-red-800">{allow.error.message}</p>}
      {canAllow ? (
        <Button className="mt-3" disabled={allow.isPending} onClick={() => { allow.mutate(); }}>
          Allow sending screens to {name}
        </Button>
      ) : (
        <p className="mt-2 font-medium">Ask an organization admin to allow this.</p>
      )}
    </Notice>
  );
}

function StartAnalysis({ project, options, canAllow }: {
  project: Project;
  options: AnalysisOptions;
  canAllow: boolean;
}) {
  const [mode, setMode] = useState<AnalysisMode>("Local");
  const refresh = useRefreshAnalysis(project.id);
  const start = useMutation({
    mutationFn: () => api<AnalysisRunSummary>("POST", `/projects/${project.id}/analysis`, { mode }),
    onSuccess: refresh,
  });
  const withdraw = useMutation({
    mutationFn: () => api("PUT", `/organizations/${project.organizationId}/ai-consent`, { provider: null }),
    onSuccess: async () => {
      setMode("Local");
      await refresh();
    },
  });
  const external = options.externalProvider;
  const needsConsent = mode === "External" && !options.externalAllowed;
  const choices = [
    {
      value: "Local" as const,
      label: "Inside Vilco",
      hint: "Reads text, shapes and colors with fixed rules. Nothing is sent elsewhere. Expect more corrections.",
      disabled: false,
    },
    {
      value: "External" as const,
      label: external === null ? "With an AI provider" : `With ${providerName(external.provider)} (${external.model})`,
      hint:
        external === null
          ? "Not available. No AI provider is configured on this server."
          : `Better at naming and grouping. Stops starting new screens at about $${options.maxCostPerRunUsd.toFixed(2)}.`,
      disabled: external === null,
    },
  ];

  return (
    <div className="space-y-4 rounded-lg border border-line bg-white p-5">
      <fieldset className="space-y-3">
        <legend className="text-sm font-medium">How should Vilco analyze your screens?</legend>
        {choices.map((choice) => (
          <label key={choice.value} className="flex items-start gap-3 text-sm">
            <input
              type="radio"
              name="analysis-mode"
              className="mt-1 size-4"
              checked={mode === choice.value}
              disabled={choice.disabled}
              onChange={() => { setMode(choice.value); }}
            />
            <span>
              <span className="font-medium">{choice.label}</span>
              <span className="block text-muted">{choice.hint}</span>
            </span>
          </label>
        ))}
      </fieldset>
      {needsConsent && external !== null && (
        <Consent project={project} provider={external.provider} canAllow={canAllow} />
      )}
      {start.isError && <ErrorNotice error={start.error} />}
      {withdraw.isError && <ErrorNotice error={withdraw.error} />}
      <div className="flex flex-wrap gap-3">
        <Button disabled={start.isPending || needsConsent} onClick={() => { start.mutate(); }}>
          {start.isPending ? "Starting…" : "Analyze designs"}
        </Button>
        {options.externalAllowed && external !== null && canAllow && (
          <Button variant="secondary" disabled={withdraw.isPending} onClick={() => { withdraw.mutate(); }}>
            Stop allowing {providerName(external.provider)}
          </Button>
        )}
      </div>
    </div>
  );
}

function RunningAnalysis({ project, runId, canEdit }: { project: Project; runId: string; canEdit: boolean }) {
  const refresh = useRefreshAnalysis(project.id);
  const run = useQuery({
    // Not shared with the review page, which would otherwise open with this unfinished snapshot.
    queryKey: ["run-progress", runId],
    queryFn: () => api<AnalysisRun>("GET", `/projects/${project.id}/analysis/${runId}`),
    refetchInterval: 1500,
  });
  const cancel = useMutation({
    mutationFn: () => api("POST", `/projects/${project.id}/analysis/${runId}/cancel`),
    onSettled: refresh,
  });
  const screens = run.data?.screens ?? [];
  const finished = screens.filter((screen) => screen.status !== "Pending").length;
  return (
    <div className="space-y-3 rounded-lg border border-line bg-white p-5">
      <p role="status" className="text-sm font-medium">
        Analyzing: {finished} of {screens.length} screens done
      </p>
      <progress className="h-2 w-full" value={finished} max={Math.max(1, screens.length)} aria-label="Analysis progress" />
      {cancel.isError && <ErrorNotice error={cancel.error} />}
      {canEdit && (
        <Button variant="secondary" disabled={cancel.isPending} onClick={() => { cancel.mutate(); }}>
          Cancel analysis
        </Button>
      )}
    </div>
  );
}

const outcomeLabels = {
  Running: { label: "Running", tone: "active" },
  Completed: { label: "Finished", tone: "good" },
  Failed: { label: "Failed", tone: "bad" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
} as const;

export function AnalysisPanel({ project, canEdit, canAllow }: {
  project: Project;
  canEdit: boolean;
  canAllow: boolean;
}) {
  const options = useQuery({
    queryKey: ["analysis-options", project.id],
    queryFn: () => api<AnalysisOptions>("GET", `/projects/${project.id}/analysis-options`),
    enabled: canEdit,
  });
  const runs = useQuery({
    queryKey: ["runs", project.id],
    queryFn: () => api<Page<AnalysisRunSummary>>("GET", `/projects/${project.id}/analysis?pageSize=5`),
    refetchInterval: (query) => (query.state.data?.items[0]?.status === "Running" ? 1500 : false),
  });
  const latest = runs.data?.items[0];
  const isRunning = latest?.status === "Running";

  return (
    <section aria-labelledby="analysis-heading" className="space-y-4">
      <h2 id="analysis-heading" className="text-lg font-semibold">
        Design analysis
      </h2>
      {runs.isPending && <Loading label="Loading analyses…" />}
      {runs.isError && <ErrorNotice error={runs.error} onRetry={() => void runs.refetch()} />}
      {isRunning && <RunningAnalysis project={project} runId={latest.id} canEdit={canEdit} />}
      {!isRunning && latest !== undefined && (
        <ul className="divide-y divide-line rounded-lg border border-line bg-white">
          {runs.data?.items.map((run, index) => (
            <li key={run.id} className="flex flex-wrap items-center justify-between gap-3 p-4 text-sm">
              <div className="space-y-1">
                <p className="flex flex-wrap items-center gap-2">
                  <Badge tone={outcomeLabels[run.status].tone}>{outcomeLabels[run.status].label}</Badge>
                  {run.mode === "Local" ? "Inside Vilco" : providerName(run.provider ?? "")} · {formatDate(run.createdAtUtc)}
                </p>
                {run.failureSummary !== null && <p className="text-red-800">{run.failureSummary}</p>}
              </div>
              {run.status !== "Running" && (
                <Link
                  className={buttonClass(index === 0 && run.status === "Completed" ? "primary" : "secondary")}
                  to={`/projects/${project.id}/analysis/${run.id}`}
                >
                  {index === 0 && run.status === "Completed" && canEdit ? "Review analysis" : "View"}
                </Link>
              )}
            </li>
          ))}
        </ul>
      )}
      {!isRunning && runs.data?.totalCount === 0 && !canEdit && (
        <p className="text-sm text-muted">No analysis yet.</p>
      )}
      {options.isError && <ErrorNotice error={options.error} onRetry={() => void options.refetch()} />}
      {!isRunning && canEdit && options.data !== undefined && (
        <>
          {latest?.status === "Completed" && (
            <p className="text-sm text-muted">
              A new analysis starts from the images again. Corrections stay with the analysis you made them in.
            </p>
          )}
          <StartAnalysis project={project} options={options.data} canAllow={canAllow} />
        </>
      )}
    </section>
  );
}
