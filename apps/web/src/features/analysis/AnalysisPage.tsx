import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useParams, useSearchParams } from "react-router";
import { Badge, Button, buttonClass, ErrorNotice, Loading, Notice, PageHeading, TextField } from "../../components/ui";
import { api } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import {
  type AnalysisRun,
  type DesignToken,
  hasRole,
  type Project,
  type ReviewStatus,
  type ScreenLink,
  type ScreenSummary,
} from "../../lib/types";
import { providerName, reviewLabels, typeLabel } from "./labels";
import { ScreenReview } from "./ScreenReview";

function TokenRow({ token, url, editable }: { token: DesignToken; url: string; editable: boolean }) {
  const client = useQueryClient();
  const save = useMutation({
    mutationFn: (body: unknown) => api("PUT", `${url}/tokens/${token.id}`, body),
    onSuccess: () => client.invalidateQueries({ queryKey: ["run"] }),
  });
  return (
    <li className="space-y-2 p-4">
      <form
        className="flex flex-wrap items-end gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          const value = new FormData(event.currentTarget).get("value");
          save.mutate({ value, reviewStatus: "Accepted", rowVersion: token.rowVersion });
        }}
      >
        {token.category === "color" && (
          <span className="size-10 rounded-md border border-slate-400" style={{ backgroundColor: token.value }} />
        )}
        <div className="w-44">
          <TextField label={typeLabel(token.name)} name="value" required maxLength={100} disabled={!editable} defaultValue={token.value} />
        </div>
        <Badge tone={reviewLabels[token.reviewStatus].tone}>{reviewLabels[token.reviewStatus].label}</Badge>
        {editable && (
          <Button type="submit" variant="secondary" disabled={save.isPending} aria-label={`Accept ${token.name}`}>
            Accept
          </Button>
        )}
      </form>
      {save.isError && <ErrorNotice error={save.error} />}
    </li>
  );
}

function LinkRow({ link, screens, url, editable }: {
  link: ScreenLink;
  screens: ScreenSummary[];
  url: string;
  editable: boolean;
}) {
  const client = useQueryClient();
  const save = useMutation({
    mutationFn: (reviewStatus: ReviewStatus) =>
      api("PUT", `${url}/links/${link.id}`, { reviewStatus, rowVersion: link.rowVersion }),
    onSuccess: () => client.invalidateQueries({ queryKey: ["run"] }),
  });
  const name = (id: string) => screens.find((screen) => screen.id === id)?.name ?? "a deleted screen";
  return (
    <li className="space-y-2 p-4 text-sm">
      <p>
        Does <strong className="font-medium">{link.elementName}</strong> on {name(link.fromScreenId)} open{" "}
        <strong className="font-medium">{name(link.toScreenId)}</strong>?
      </p>
      <p className="text-muted">{link.reason}</p>
      <div className="flex flex-wrap items-center gap-2">
        <Badge tone={reviewLabels[link.reviewStatus].tone}>{reviewLabels[link.reviewStatus].label}</Badge>
        {editable && (
          <>
            <Button variant="secondary" disabled={save.isPending} onClick={() => { save.mutate("Accepted"); }}>
              Yes
            </Button>
            <Button variant="secondary" disabled={save.isPending} onClick={() => { save.mutate("Rejected"); }}>
              No
            </Button>
          </>
        )}
      </div>
      {save.isError && <ErrorNotice error={save.error} />}
    </li>
  );
}

export function AnalysisPage() {
  const { projectId = "", runId = "" } = useParams();
  const [search, setSearch] = useSearchParams();
  const url = `/projects/${projectId}/analysis/${runId}`;
  const organizations = useOrganizations();
  const project = useQuery({
    queryKey: ["project", projectId],
    queryFn: () => api<Project>("GET", `/projects/${projectId}`),
  });
  const run = useQuery({ queryKey: ["run", runId], queryFn: () => api<AnalysisRun>("GET", url) });

  if (project.isPending || run.isPending) {
    return <Loading label="Loading analysis…" />;
  }
  if (project.isError || run.isError) {
    return <ErrorNotice error={project.error ?? run.error} />;
  }

  const { screens, tokens, links, sharedPatterns, isEditable } = run.data;
  const role = organizations.data?.find((candidate) => candidate.id === project.data.organizationId)?.role;
  const editable = isEditable && hasRole(role, "Member");
  const ready = screens.filter((screen) => screen.status === "Ready");
  const failed = screens.filter((screen) => screen.status === "Failed");
  const current = ready.find((screen) => screen.id === search.get("screen")) ?? ready[0];
  const { mode, provider, model } = run.data.run;

  return (
    <div className="space-y-8">
      <div className="space-y-2">
        <Link className="text-sm font-medium text-accent underline underline-offset-2" to={`/projects/${projectId}`}>
          {project.data.name}
        </Link>
        <PageHeading title="Review analysis" />
        <p className="max-w-2xl text-sm text-muted">
          {mode === "Local"
            ? "Analyzed inside Vilco."
            : `Analyzed by ${providerName(provider ?? "")} (${model ?? ""}), estimated cost $${run.data.estimatedCostUsd.toFixed(2)}.`}{" "}
          Accept what is right and correct what is not. Rejected items are left out of your blueprint.
        </p>
      </div>
      {!isEditable && <Notice tone="info">This analysis is read-only. Only the latest finished analysis can be changed.</Notice>}
      {failed.length > 0 && (
        <Notice tone="error">
          <ul className="space-y-1">
            {failed.map((screen) => (
              <li key={screen.id}>
                <strong className="font-medium">{screen.name}:</strong> {screen.failureSummary}
              </li>
            ))}
          </ul>
        </Notice>
      )}
      {current === undefined ? (
        <p className="text-sm text-muted">There are no analyzed screens to show.</p>
      ) : (
        <section aria-labelledby="screens-heading" className="space-y-5">
          <h2 id="screens-heading" className="text-lg font-semibold">
            Screens
          </h2>
          <nav aria-label="Screens" className="flex flex-wrap gap-2">
            {ready.map((screen) => (
              <Button
                key={screen.id}
                variant={screen.id === current.id ? "primary" : "secondary"}
                aria-current={screen.id === current.id ? "page" : undefined}
                onClick={() => { setSearch({ screen: screen.id }, { replace: true }); }}
              >
                {screen.name}
                {screen.pendingCount > 0 && ` (${screen.pendingCount} to review)`}
              </Button>
            ))}
          </nav>
          <ScreenReview key={current.id} projectId={projectId} runId={runId} screen={current} editable={editable} />
        </section>
      )}
      {editable && (
        <Link className={buttonClass()} to={`/projects/${projectId}/questions`}>
          Continue to questions
        </Link>
      )}
      {links.length > 0 && (
        <section aria-labelledby="links-heading" className="space-y-3">
          <h2 id="links-heading" className="text-lg font-semibold">
            Possible navigation
          </h2>
          <ul className="divide-y divide-line rounded-lg border border-line bg-white">
            {links.map((link) => (
              <LinkRow key={link.id} link={link} screens={screens} url={url} editable={editable} />
            ))}
          </ul>
        </section>
      )}
      {tokens.length > 0 && (
        <section aria-labelledby="tokens-heading" className="space-y-3">
          <h2 id="tokens-heading" className="text-lg font-semibold">
            Design tokens
          </h2>
          <ul className="grid rounded-lg border border-line bg-white md:grid-cols-2">
            {tokens.map((token) => (
              <TokenRow key={`${token.id}-${token.rowVersion}`} token={token} url={url} editable={editable} />
            ))}
          </ul>
        </section>
      )}
      {sharedPatterns.length > 0 && (
        <section aria-labelledby="patterns-heading" className="space-y-3">
          <h2 id="patterns-heading" className="text-lg font-semibold">
            Repeated across screens
          </h2>
          <ul className="list-disc space-y-1 pl-5 text-sm">
            {sharedPatterns.map((pattern) => (
              <li key={`${pattern.type}-${pattern.text}`}>
                {typeLabel(pattern.type)} “{pattern.text}” on {pattern.screenIds.length} screens
              </li>
            ))}
          </ul>
        </section>
      )}
    </div>
  );
}
