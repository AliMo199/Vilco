import { useQueryClient } from "@tanstack/react-query";
import { DeleteForm } from "../../components/DeleteForm";
import { PageHeading } from "../../components/ui";
import { api } from "../../lib/api";
import { setSession, useSession } from "../../lib/session";

export function AccountPage() {
  const client = useQueryClient();
  const session = useSession();
  return (
    <div className="space-y-6">
      <PageHeading title="Your account" />
      <dl className="grid max-w-xl gap-4 rounded-lg border border-line bg-white p-5 text-sm sm:grid-cols-2">
        <div>
          <dt className="text-muted">Name</dt>
          <dd className="font-medium break-words">{session.data?.displayName}</dd>
        </div>
        <div>
          <dt className="text-muted">Email</dt>
          <dd className="font-medium break-all">{session.data?.email}</dd>
        </div>
      </dl>
      <DeleteForm
        heading="Delete your account"
        buttonLabel="Delete account"
        field={{ name: "password", label: "Your password", type: "password", autoComplete: "current-password" }}
        onDelete={(password) => api("POST", "/auth/delete-account", { password })}
        onDeleted={() => { setSession(client, null); }}
      >
        <p>Your name, email address and password are removed. You cannot undo this.</p>
        <p>
          Organizations where you are the only member are deleted with all their projects. In other organizations, your work
          stays and shows “Deleted user”.
        </p>
      </DeleteForm>
    </div>
  );
}
