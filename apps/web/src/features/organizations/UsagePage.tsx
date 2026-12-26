import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Link, useNavigate, useParams } from "react-router";
import { DeleteForm } from "../../components/DeleteForm";
import { ErrorNotice, Loading, PageHeading } from "../../components/ui";
import { api } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import { hasRole, type Usage } from "../../lib/types";

const numbers = new Intl.NumberFormat("en", { maximumFractionDigits: 1 });
const dollars = new Intl.NumberFormat("en", { style: "currency", currency: "USD" });
const number = (value: number) => numbers.format(value);
const money = (value: number) => dollars.format(value);
const megabytes = (bytes: number) => `${number(bytes / (1024 * 1024))} MB`;

const items: Record<string, { label: string; isMonthly: boolean; format: (value: number) => string }> = {
  projects: { label: "Projects", isMonthly: false, format: number },
  storage_bytes: { label: "Stored designs and downloads", isMonthly: false, format: megabytes },
  analyzed_screens: { label: "Analyzed screens", isMonthly: true, format: number },
  generations: { label: "Generated applications, with repairs", isMonthly: true, format: number },
  code_changes: { label: "Changes to existing code", isMonthly: true, format: number },
  build_minutes: { label: "Build and test minutes", isMonthly: true, format: number },
  ai_cost_usd: { label: "Estimated cost of external AI", isMonthly: true, format: money },
};

export function UsagePage() {
  const { organizationId = "" } = useParams();
  const client = useQueryClient();
  const navigate = useNavigate();
  const organizations = useOrganizations();
  const organization = organizations.data?.find((candidate) => candidate.id === organizationId);
  const usage = useQuery({
    queryKey: ["usage", organizationId],
    queryFn: () => api<Usage>("GET", `/organizations/${organizationId}/usage`),
  });
  if (usage.isPending || organizations.isPending) {
    return <Loading label="Loading usage…" />;
  }
  if (usage.isError) {
    return <ErrorNotice error={usage.error} onRetry={() => void usage.refetch()} />;
  }

  const month = new Date(usage.data.monthStartUtc).toLocaleString("en", {
    month: "long",
    year: "numeric",
    timeZone: "UTC",
  });
  return (
    <div className="space-y-6">
      <PageHeading title={`${organization?.name ?? "Organization"} usage`}>
        <Link
          className="text-sm font-medium text-accent underline underline-offset-2"
          to={`/organizations/${organizationId}/members`}
        >
          Members
        </Link>
      </PageHeading>
      <ul className="divide-y divide-line rounded-lg border border-line bg-white">
        {usage.data.items.map(({ key, used, limit }) => {
          const item = items[key] ?? { label: key, isMonthly: false, format: number };
          return (
            <li key={key} className="space-y-2 p-4">
              <div className="flex flex-wrap justify-between gap-x-4 gap-y-1 text-sm">
                <span className="font-medium">
                  {item.label}
                  {item.isMonthly && <span className="font-normal text-muted"> in {month}</span>}
                </span>
                <span>
                  {item.format(used)}
                  {limit !== null && ` of ${item.format(limit)}`}
                </span>
              </div>
              {limit !== null && (
                <progress className="h-2 w-full" value={Math.min(used, limit)} max={limit} aria-label={item.label} />
              )}
            </li>
          );
        })}
      </ul>
      <p className="text-sm text-muted">Monthly numbers start again on the first of the month, in UTC.</p>
      {organization !== undefined && hasRole(organization.role, "Owner") && (
        <DeleteForm
          heading={`Delete ${organization.name}`}
          buttonLabel="Delete organization"
          field={{ name: "name", label: `Type ${organization.name} to confirm` }}
          onDelete={(name) => api("POST", `/organizations/${organizationId}/delete`, { name })}
          onDeleted={async () => {
            await navigate("/");
            await client.invalidateQueries({ queryKey: ["organizations"] });
            await client.invalidateQueries({ queryKey: ["projects"] });
          }}
        >
          <p>
            All projects of this organization go with it, for every member: designs, blueprints and generated applications.
            Nobody can bring them back.
          </p>
        </DeleteForm>
      )}
    </div>
  );
}
