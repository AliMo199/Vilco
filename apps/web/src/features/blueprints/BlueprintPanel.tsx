import { useQuery } from "@tanstack/react-query";
import { Link } from "react-router";
import { Badge, buttonClass, ErrorNotice } from "../../components/ui";
import { api } from "../../lib/api";
import type { BlueprintVersion, Project, ProjectStatus } from "../../lib/types";
import { formatDate } from "../projects/labels";
import { versionBadges } from "./BlueprintPage";

const beforeAnalysis: ProjectStatus[] = ["Draft", "Uploading", "Processing"];

export function BlueprintPanel({ project }: { project: Project }) {
  const versions = useQuery({
    queryKey: ["blueprints", project.id],
    queryFn: () => api<BlueprintVersion[]>("GET", `/projects/${project.id}/blueprints`),
  });
  const isReady = !beforeAnalysis.includes(project.status);
  return (
    <section aria-labelledby="blueprint-heading" className="space-y-4">
      <h2 id="blueprint-heading" className="text-lg font-semibold">
        Blueprint
      </h2>
      {!isReady && versions.data?.length === 0 && (
        <p className="text-sm text-muted">Analyze and review your designs first. Then a few questions lead to the blueprint.</p>
      )}
      {isReady && (
        <Link className={buttonClass("secondary")} to={`/projects/${project.id}/questions`}>
          {versions.data?.length === 0 ? "Continue to questions" : "Questions and requirements"}
        </Link>
      )}
      {versions.isError && <ErrorNotice error={versions.error} onRetry={() => void versions.refetch()} />}
      {versions.data !== undefined && versions.data.length > 0 && (
        <ul className="divide-y divide-line rounded-lg border border-line bg-white text-sm">
          {versions.data.map((version) => (
            <li key={version.id} className="flex flex-wrap items-center justify-between gap-3 p-4">
              <span className="flex flex-wrap items-center gap-2">
                <Badge tone={versionBadges[version.status].tone}>{versionBadges[version.status].label}</Badge>
                Version {version.versionNumber} · {formatDate(version.updatedAtUtc)}
              </span>
              <Link className={buttonClass("secondary")} to={`/projects/${project.id}/blueprints/${version.id}`}>
                Open version {version.versionNumber}
              </Link>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
