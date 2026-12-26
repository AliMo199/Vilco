import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { SubmitEvent } from "react";
import { Link, useParams } from "react-router";
import { Button, ErrorNotice, Loading, Notice, PageHeading, SelectField, TextField } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import { useOrganizations, useSession } from "../../lib/session";
import { hasRole, type Member, type OrganizationRole } from "../../lib/types";

const roles: { value: OrganizationRole; label: string }[] = [
  { value: "Viewer", label: "Viewer: can look" },
  { value: "Member", label: "Member: can edit projects" },
  { value: "Admin", label: "Admin: can manage people" },
  { value: "Owner", label: "Owner: full control" },
];

export function MembersPage() {
  const { organizationId = "" } = useParams();
  const client = useQueryClient();
  const session = useSession();
  const organizations = useOrganizations();
  const organization = organizations.data?.find((candidate) => candidate.id === organizationId);
  const path = `/organizations/${organizationId}/members`;
  const members = useQuery({ queryKey: ["members", organizationId], queryFn: () => api<Member[]>("GET", path) });

  const refresh = () =>
    Promise.all([
      client.invalidateQueries({ queryKey: ["members", organizationId] }),
      client.invalidateQueries({ queryKey: ["organizations"] }),
    ]);
  const add = useMutation({
    mutationFn: (values: Record<string, FormDataEntryValue>) => api("POST", path, values),
    onSuccess: refresh,
  });
  const change = useMutation({
    mutationFn: ({ userId, role }: { userId: string; role: OrganizationRole | null }) =>
      role === null ? api("DELETE", `${path}/${userId}`) : api("PUT", `${path}/${userId}`, { role }),
    onSuccess: refresh,
  });

  if (members.isPending || organizations.isPending) {
    return <Loading label="Loading members…" />;
  }
  if (members.isError) {
    return <ErrorNotice error={members.error} onRetry={() => void members.refetch()} />;
  }

  const actorRole = organization?.role;
  const canManage = hasRole(actorRole, "Admin");
  const grantable = roles.filter((role) => hasRole(actorRole, role.value));
  const emailError = add.error instanceof ApiError ? add.error.fieldErrors.email : undefined;

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;
    add.mutate(Object.fromEntries(new FormData(form)), {
      onSuccess: () => { form.reset(); },
    });
  }

  return (
    <div className="space-y-6">
      <PageHeading title={`${organization?.name ?? "Organization"} members`}>
        {hasRole(actorRole, "Member") && (
          <span className="flex flex-wrap gap-4 text-sm font-medium text-accent underline underline-offset-2">
            <Link to={`/organizations/${organizationId}/usage`}>Usage and limits</Link>
            <Link to={`/organizations/${organizationId}/ai`}>AI model</Link>
          </span>
        )}
      </PageHeading>
      {change.isError && <ErrorNotice error={change.error} />}
      <ul className="divide-y divide-line rounded-lg border border-line bg-white">
        {members.data.map((member) => {
          const editable = canManage && hasRole(actorRole, member.role) && member.userId !== session.data?.id;
          return (
            <li key={member.userId} className="flex flex-wrap items-center justify-between gap-4 p-4">
              <div className="min-w-0">
                <p className="font-medium break-words">{member.displayName}</p>
                <p className="text-sm break-all text-muted">{member.email}</p>
              </div>
              {editable ? (
                <div className="flex flex-wrap items-end gap-2">
                  <SelectField
                    label={`Role for ${member.displayName}`}
                    value={member.role}
                    disabled={change.isPending}
                    onChange={(event) => {
                      change.mutate({ userId: member.userId, role: event.target.value as OrganizationRole });
                    }}
                  >
                    {grantable.map((role) => (
                      <option key={role.value} value={role.value}>
                        {role.label}
                      </option>
                    ))}
                  </SelectField>
                  <Button
                    variant="danger"
                    disabled={change.isPending}
                    aria-label={`Remove ${member.displayName}`}
                    onClick={() => { change.mutate({ userId: member.userId, role: null }); }}
                  >
                    Remove
                  </Button>
                </div>
              ) : (
                <span className="text-sm">{member.role}</span>
              )}
            </li>
          );
        })}
      </ul>
      {canManage && (
        <form className="max-w-xl space-y-4" onSubmit={submit}>
          <h2 className="text-lg font-semibold">Add someone</h2>
          {add.isSuccess && <Notice tone="success">Member added.</Notice>}
          {add.isError && emailError === undefined && <ErrorNotice error={add.error} />}
          <TextField
            label="Email"
            name="email"
            type="email"
            required
            hint="They need a Vilco account with a confirmed email address."
            error={emailError}
          />
          <SelectField label="Role" name="role" defaultValue="Member">
            {grantable.map((role) => (
              <option key={role.value} value={role.value}>
                {role.label}
              </option>
            ))}
          </SelectField>
          <Button type="submit" disabled={add.isPending}>
            {add.isPending ? "Adding…" : "Add member"}
          </Button>
        </form>
      )}
    </div>
  );
}
