import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router";
import { Badge, buttonClass, ErrorNotice } from "../../components/ui";
import { api } from "../../lib/api";
import type { Generation, Page } from "../../lib/types";
import { formatDate } from "../projects/labels";
import { generationBadges } from "./GenerationPage";

export function GenerationPanel({ projectId }: { projectId: string }) {
  const generations = useQuery({
    queryKey: ["generations", projectId],
    queryFn: () => api<Page<Generation>>("GET", `/projects/${projectId}/generation-jobs?pageSize=5`),
    refetchInterval: (query) => (query.state.data?.items[0]?.status === "Running" ? 2000 : false),
  });
  return (
    <section aria-labelledby="generation-heading" className="space-y-4">
      <h2 id="generation-heading" className="text-lg font-semibold">
        Generated applications
      </h2>
      {generations.isError && <ErrorNotice error={generations.error} onRetry={() => void generations.refetch()} />}
      {generations.data?.totalCount === 0 && (
        <p className="text-sm text-muted">Approve a blueprint, then generate your application from it.</p>
      )}
      {generations.data !== undefined && generations.data.items.length > 0 && (
        <ul className="divide-y divide-line rounded-lg border border-line bg-white text-sm">
          {generations.data.items.map((generation) => (
            <li key={generation.id} className="flex flex-wrap items-center justify-between gap-3 p-4">
              <span className="flex flex-wrap items-center gap-2">
                <Badge tone={generationBadges[generation.status].tone}>{generationBadges[generation.status].label}</Badge>
                From blueprint version {generation.blueprintVersionNumber} · {formatDate(generation.createdAtUtc)}
                {generation.repairAttempt > 0 && ` · attempt ${generation.repairAttempt} to match your design`}
              </span>
              <Link className={buttonClass("secondary")} to={`/projects/${projectId}/generations/${generation.id}`}>
                Open
              </Link>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
