import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading, Notice, PageHeading } from "../../components/ui";
import { api } from "../../lib/api";
import type { Capture, ContentLink, Generation, GenerationDetail, ReportScreen } from "../../lib/types";
import { useProject } from "../projects/useProject";

export const generationBadges = {
  Running: { label: "Running", tone: "active" },
  Succeeded: { label: "Ready", tone: "good" },
  Failed: { label: "Failed", tone: "bad" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
} as const;

const stages: { stage: Generation["stage"]; label: string }[] = [
  { stage: "WritingFiles", label: "Writing the source files" },
  { stage: "Building", label: "Building and testing in a sealed environment" },
  { stage: "Inspecting", label: "Comparing the pages with your design" },
  { stage: "Packaging", label: "Preparing the download" },
];

const checkLabels: Record<string, string> = {
  secrets: "No passwords or keys in the files",
  typecheck: "Types",
  lint: "Code style",
  test: "Tests",
  build: "Production build",
  pages: "Every page opens without errors",
  accessibility: "Accessibility",
  visual_comparison: "Comparison with your design",
  dependency_scan: "Known security problems in packages",
  backend_build: "Backend build",
  migrations: "Database tables",
  backend_format: "Backend code style",
  backend_test: "Backend tests on a real database",
  integration: "Screens, backend and database work together",
};

const checkBadges: Record<string, { label: string; tone: "neutral" | "good" | "bad" | "active" }> = {
  passed: { label: "Passed", tone: "good" },
  failed: { label: "Failed", tone: "bad" },
  warning: { label: "Warning", tone: "active" },
  not_run: { label: "Not run", tone: "neutral" },
  blocked: { label: "Blocked", tone: "bad" },
};

/** Short explanations are shown at once. Output of tools is folded away. */
function showsDetail({ name, status }: { name: string; status: string }): boolean {
  return (
    status === "not_run" ||
    name === "visual_comparison" ||
    (status === "passed" && (name === "integration" || name === "dependency_scan"))
  );
}

function Picture({ url, queryKey, alt }: { url: string; queryKey: string; alt: string }) {
  const link = useQuery({
    queryKey: ["content-link", queryKey],
    queryFn: () => api<ContentLink>("POST", url),
    staleTime: 4 * 60_000,
    retry: false,
  });
  return (
    <div className="overflow-hidden rounded-lg border border-line bg-slate-100">
      {link.data !== undefined && <img src={link.data.url} alt={alt} loading="lazy" className="w-full" />}
      {link.isPending && <p className="p-6 text-sm text-muted">Loading picture…</p>}
      {link.isError && <p className="p-6 text-sm text-muted">This picture is no longer available.</p>}
    </div>
  );
}

function Progress({ generation, canEdit }: { generation: Generation; canEdit: boolean }) {
  const client = useQueryClient();
  const cancel = useMutation({
    mutationFn: () => api("POST", `/generation-jobs/${generation.id}/cancel`),
    onSettled: () => client.invalidateQueries({ queryKey: ["generation", generation.id] }),
  });
  const current = stages.findIndex(({ stage }) => stage === generation.stage);
  return (
    <section aria-label="Progress" className="space-y-4 rounded-lg border border-line bg-white p-5">
      <p role="status" className="font-medium">
        Step {current + 1} of {stages.length}: {stages[current]?.label}
      </p>
      <progress className="h-2 w-full" value={current} max={stages.length} aria-label="Generation progress" />
      <p className="text-sm text-muted">This usually takes one to two minutes. You can leave this page.</p>
      {cancel.isError && <ErrorNotice error={cancel.error} />}
      {canEdit && (
        <Button variant="secondary" disabled={cancel.isPending} onClick={() => { cancel.mutate(); }}>
          Cancel
        </Button>
      )}
    </section>
  );
}

function Download({ generation }: { generation: Generation }) {
  const download = useMutation({
    mutationFn: () => api<ContentLink>("POST", `/generation-jobs/${generation.id}/archive-link`),
    onSuccess: (link) => { window.location.assign(link.url); },
  });
  return (
    <section aria-labelledby="download-heading" className="space-y-3 rounded-lg border border-line bg-white p-5">
      <h2 id="download-heading" className="text-lg font-semibold">
        Your project is ready
      </h2>
      <p className="text-sm text-muted">
        {generation.fileCount} source files, {(generation.archiveSizeBytes / 1024).toFixed(0)} KB. The README explains how to
        run it.
      </p>
      {download.isError && <ErrorNotice error={download.error} />}
      <Button disabled={download.isPending} onClick={() => { download.mutate(); }}>
        Download ZIP
      </Button>
    </section>
  );
}

/** Offers a repair, or says where the better version is. */
function Improvement({ detail, projectId, canEdit }: { detail: GenerationDetail; projectId: string; canEdit: boolean }) {
  const { generation, repair, betterVersionId } = detail;
  const client = useQueryClient();
  const navigate = useNavigate();
  const start = useMutation({
    mutationFn: () => api<Generation>("POST", `/generation-jobs/${generation.id}/repair`),
    onSuccess: async (created) => {
      void client.invalidateQueries({ queryKey: ["project", projectId] });
      void client.invalidateQueries({ queryKey: ["generations", projectId] });
      await navigate(`/projects/${projectId}/generations/${created.id}`);
    },
    onSettled: () => client.invalidateQueries({ queryKey: ["generation", generation.id] }),
  });
  return (
    <section aria-labelledby="improve-heading" className="space-y-3 rounded-lg border border-line bg-white p-5">
      <h2 id="improve-heading" className="text-lg font-semibold">
        Match with your design
      </h2>
      {generation.repairOutcome === "Improved" && (
        <p className="text-sm">This version matches your design better than the one it was made from.</p>
      )}
      {betterVersionId !== null && (
        <p className="text-sm">
          {generation.repairOutcome === "NotImproved"
            ? "This attempt did not help. Use the version it was made from. "
            : "A newer version matches your design better. "}
          <Link
            className="font-medium text-accent underline underline-offset-2"
            to={`/projects/${projectId}/generations/${betterVersionId}`}
          >
            Open the better version
          </Link>
        </p>
      )}
      {repair.isAvailable ? (
        <>
          <p className="text-sm text-muted">
            Some elements sit too high or too low. Vilco can correct the spacing, then build the project and run every check
            again. This version stays available. Attempts left: {repair.attemptsLeft}.
          </p>
          {start.isError && <ErrorNotice error={start.error} />}
          {canEdit && (
            <Button variant="secondary" disabled={start.isPending} onClick={() => { start.mutate(); }}>
              Improve the match
            </Button>
          )}
        </>
      ) : (
        betterVersionId === null && <p className="text-sm text-muted">{repair.reason}</p>
      )}
    </section>
  );
}

function PageComparison({
  generationId,
  projectId,
  capture,
  screen,
}: {
  generationId: string;
  projectId: string;
  capture: Capture;
  screen: ReportScreen | undefined;
}) {
  const [showsDifferences, setShowsDifferences] = useState(false);
  const differences = screen?.differences ?? [];
  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h3 className="font-medium">{capture.screenName}</h3>
        {capture.hasDifference && (
          <button
            type="button"
            className={buttonClass("secondary")}
            aria-pressed={showsDifferences}
            aria-label={`Mark differences on ${capture.screenName}`}
            onClick={() => { setShowsDifferences(!showsDifferences); }}
          >
            Mark differences
          </button>
        )}
      </div>
      {screen !== undefined && screen.similarity !== null && (
        <p className="text-sm text-muted">
          {screen.foundElements} of {screen.expectedElements} elements found · similarity{" "}
          {Math.round(screen.similarity * 100)}%
        </p>
      )}
      <div className="grid items-start gap-4 md:grid-cols-2">
        <figure className="space-y-1">
          {capture.assetId === null ? (
            <p className="text-sm text-muted">The design file is not available.</p>
          ) : (
            <Picture
              url={`/projects/${projectId}/design-assets/${capture.assetId}/content-link?variant=Normalized`}
              queryKey={`${capture.assetId}-normalized`}
              alt={`Your design of ${capture.screenName}`}
            />
          )}
          <figcaption className="text-sm text-muted">Your design</figcaption>
        </figure>
        <figure className="space-y-1">
          {showsDifferences ? (
            <Picture
              url={`/generation-jobs/${generationId}/captures/${capture.id}/difference-link`}
              queryKey={`${capture.id}-difference`}
              alt={`Differences on ${capture.screenName}, marked in red`}
            />
          ) : (
            <Picture
              url={`/generation-jobs/${generationId}/captures/${capture.id}/link`}
              queryKey={capture.id}
              alt={`The generated page ${capture.screenName}`}
            />
          )}
          <figcaption className="text-sm text-muted">
            {showsDifferences ? "Generated page, differences in red" : "Generated page"}
          </figcaption>
        </figure>
      </div>
      {differences.length > 0 && (
        <details className="rounded-lg border border-line bg-white p-4 text-sm">
          <summary className="cursor-pointer font-medium">
            {differences.length === 1 ? "1 difference" : `${differences.length} differences`}
          </summary>
          <ul className="mt-3 space-y-1">
            {differences.map((difference, index) => (
              <li key={index}>
                <span className="font-medium">{difference.element}</span>: {difference.message}
              </li>
            ))}
          </ul>
        </details>
      )}
    </div>
  );
}

function Results({ detail, projectId }: { detail: GenerationDetail; projectId: string }) {
  const { generation, report, captures } = detail;
  return (
    <>
      {captures.length > 0 && (
        <section aria-labelledby="pages-heading" className="space-y-5">
          <h2 id="pages-heading" className="text-lg font-semibold">
            Your design and the generated pages
          </h2>
          <p className="text-sm text-muted">
            Similarity compares shapes and text pixel by pixel. Another font or a few pixels of offset lower it a lot, so use it
            to compare versions, not as a grade.
          </p>
          {captures.map((capture, index) => (
            <PageComparison
              key={capture.id}
              generationId={generation.id}
              projectId={projectId}
              capture={capture}
              screen={report.screens[index]}
            />
          ))}
        </section>
      )}
      <section aria-labelledby="checks-heading" className="space-y-3">
        <h2 id="checks-heading" className="text-lg font-semibold">
          Checks
        </h2>
        <ul className="divide-y divide-line rounded-lg border border-line bg-white text-sm">
          {report.checks.map((check) => {
            const badge = checkBadges[check.status] ?? { label: check.status, tone: "neutral" as const };
            return (
              <li key={check.name} className="space-y-2 p-4">
                <div className="flex flex-wrap items-center justify-between gap-3">
                  <span className="font-medium">{checkLabels[check.name] ?? check.name}</span>
                  <Badge tone={badge.tone}>{badge.label}</Badge>
                </div>
                {showsDetail(check) && (
                  <p className="whitespace-pre-line text-muted">{check.detail}</p>
                )}
                {!showsDetail(check) && check.status !== "passed" && check.detail !== "" && (
                  <details>
                    <summary className="cursor-pointer">Details</summary>
                    <pre tabIndex={0} aria-label={`Details of ${checkLabels[check.name] ?? check.name}`} className="mt-2 max-h-80 overflow-auto rounded-md bg-slate-900 p-3 text-xs text-slate-100">
                      {check.detail}
                    </pre>
                  </details>
                )}
              </li>
            );
          })}
        </ul>
      </section>
      <section aria-labelledby="limits-heading" className="space-y-3">
        <h2 id="limits-heading" className="text-lg font-semibold">
          What to know before you use it
        </h2>
        <ul className="list-disc space-y-1 pl-5 text-sm">
          {report.knownLimitations.map((limitation, index) => (
            <li key={index}>{limitation}</li>
          ))}
        </ul>
      </section>
    </>
  );
}

export function GenerationPage() {
  const { projectId = "", generationId = "" } = useParams();
  const client = useQueryClient();
  const { project, error, canEdit } = useProject(projectId);
  const detail = useQuery({
    queryKey: ["generation", generationId],
    queryFn: () => api<GenerationDetail>("GET", `/generation-jobs/${generationId}`),
    refetchInterval: (query) => (query.state.data?.generation.status === "Running" ? 1500 : false),
  });
  const status = detail.data?.generation.status;
  useEffect(() => {
    if (status !== undefined && status !== "Running") {
      void client.invalidateQueries({ queryKey: ["project", projectId] });
      void client.invalidateQueries({ queryKey: ["generations", projectId] });
    }
  }, [client, projectId, status]);

  if (error !== null || detail.isError) {
    return <ErrorNotice error={error ?? detail.error} onRetry={() => void detail.refetch()} />;
  }
  if (project === undefined || detail.data === undefined) {
    return <Loading label="Loading…" />;
  }

  const { generation } = detail.data;
  return (
    <div className="space-y-8">
      <div className="space-y-2">
        <Link className="text-sm font-medium text-accent underline underline-offset-2" to={`/projects/${projectId}`}>
          {project.name}
        </Link>
        <PageHeading title="Generated application">
          <Badge tone={generationBadges[generation.status].tone}>{generationBadges[generation.status].label}</Badge>
        </PageHeading>
        <p className="text-sm text-muted">
          From blueprint version {generation.blueprintVersionNumber}
          {generation.repairAttempt > 0 && ` · attempt ${generation.repairAttempt} to match your design`}
        </p>
      </div>
      {generation.status === "Running" && <Progress generation={generation} canEdit={canEdit} />}
      {generation.status === "Failed" && (
        <Notice tone="error">{generation.failureSummary ?? "The project could not be generated."}</Notice>
      )}
      {(generation.status === "Failed" || generation.status === "Cancelled") && generation.repairOfId !== null && (
        <p className="text-sm">
          The version before this attempt is still ready.{" "}
          <Link
            className="font-medium text-accent underline underline-offset-2"
            to={`/projects/${projectId}/generations/${generation.repairOfId}`}
          >
            Open it
          </Link>
        </p>
      )}
      {generation.status === "Cancelled" && <Notice tone="info">This generation was cancelled.</Notice>}
      {generation.status === "Succeeded" && <Download generation={generation} />}
      {generation.status === "Succeeded" && generation.visualScore !== null && (
        <Improvement detail={detail.data} projectId={projectId} canEdit={canEdit} />
      )}
      {generation.status !== "Running" && generation.status !== "Cancelled" && (
        <Results detail={detail.data} projectId={projectId} />
      )}
    </div>
  );
}
