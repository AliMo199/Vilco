import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { Link } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading } from "../../components/ui";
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

function StartAnalysis({ project, options, canConnect }: {
  project: Project;
  options: AnalysisOptions;
  canConnect: boolean;
}) {
  const [mode, setMode] = useState<AnalysisMode>("Local");
  const refresh = useRefreshAnalysis(project.id);
  const start = useMutation({
    mutationFn: () => api<AnalysisRunSummary>("POST", `/projects/${project.id}/analysis`, { mode }),
    onSuccess: refresh,
  });
  const ai = options.ai;
  const choices = [
    {
      value: "Local" as const,
      label: "Inside Vilco",
      hint: "Reads text, shapes and colors with fixed rules. Nothing is sent elsewhere. Expect more corrections.",
      disabled: false,
    },
    {
      value: "External" as const,
      label: ai === null ? "With an AI model" : `With ${ai.model} at ${ai.host}`,
      hint:
        ai === null
          ? "Not available yet. Connect Anthropic, OpenAI or a model on your own computer first."
          : `Better at naming and grouping. Your screens and the text in them are sent to ${ai.host}. Stops starting new screens at about $${options.maxCostPerRunUsd.toFixed(2)}.`,
      disabled: ai === null,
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
      {start.isError && <ErrorNotice error={start.error} />}
      <div className="flex flex-wrap gap-3">
        <Button disabled={start.isPending} onClick={() => { start.mutate(); }}>
          {start.isPending ? "Starting…" : "Analyze designs"}
        </Button>
        {canConnect && (
          <Link className={buttonClass("secondary")} to={`/organizations/${project.organizationId}/ai`}>
            {ai === null ? "Connect an AI model" : "Change the AI model"}
          </Link>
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

export function AnalysisPanel({ project, canEdit, canConnect }: {
  project: Project;
  canEdit: boolean;
  canConnect: boolean;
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
          <StartAnalysis project={project} options={options.data} canConnect={canConnect} />
        </>
      )}
    </section>
  );
}
