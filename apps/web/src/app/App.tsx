import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Link, Navigate, Outlet, Route, Routes, useLocation } from "react-router";
import { Button, ErrorNotice, Loading, Notice, PageHeading } from "../components/ui";
import {
  ConfirmEmailPage,
  ForgotPasswordPage,
  LoginPage,
  RegisterPage,
  ResetPasswordPage,
} from "../features/auth/AuthPages";
import { AccountPage } from "../features/auth/AccountPage";
import { AnalysisPage } from "../features/analysis/AnalysisPage";
import { BlueprintPage } from "../features/blueprints/BlueprintPage";
import { QuestionsPage } from "../features/blueprints/QuestionsPage";
import { GenerationPage } from "../features/generation/GenerationPage";
import { MembersPage } from "../features/organizations/MembersPage";
import { ChangePage } from "../features/code/ChangePage";
import { AiConnectionPage } from "../features/organizations/AiConnectionPage";
import { UsagePage } from "../features/organizations/UsagePage";
import { DashboardPage } from "../features/projects/DashboardPage";
import { NewProjectPage } from "../features/projects/ProjectForm";
import { ProjectPage } from "../features/projects/ProjectPage";
import { api } from "../lib/api";
import { setSession, useOrganizations, useSession } from "../lib/session";
import type { Account } from "../lib/types";

function UnconfirmedEmail({ account }: { account: Account }) {
  const resend = useMutation({ mutationFn: () => api("POST", "/auth/resend-confirmation") });
  return (
    <Notice tone="info">
      Confirm {account.email} so that others can add you to their organizations.{" "}
      {resend.isSuccess ? (
        "A new link is on its way."
      ) : (
        <button
          type="button"
          className="font-medium underline"
          disabled={resend.isPending}
          onClick={() => { resend.mutate(); }}
        >
          Send a new link
        </button>
      )}
    </Notice>
  );
}

function AppShell({ account }: { account: Account }) {
  const client = useQueryClient();
  const organizations = useOrganizations();
  const logout = useMutation({
    mutationFn: () => api("POST", "/auth/logout"),
    onSuccess: () => { setSession(client, null); },
  });
  return (
    <div className="min-h-screen">
      <a href="#main" className="sr-only focus:not-sr-only focus:absolute focus:bg-white focus:p-3">
        Skip to content
      </a>
      <header className="border-b border-line bg-white">
        <div className="mx-auto flex max-w-6xl flex-wrap items-center justify-between gap-x-6 gap-y-2 px-4 py-3">
          <Link to="/" className="text-lg font-semibold tracking-tight text-accent">
            Vilco
          </Link>
          <nav aria-label="Main" className="flex flex-wrap items-center gap-x-5 gap-y-2 text-sm">
            <Link to="/" className="py-2 hover:underline">
              Projects
            </Link>
            {organizations.data?.map((organization) => (
              <Link
                key={organization.id}
                to={`/organizations/${organization.id}/members`}
                className="py-2 hover:underline"
              >
                {organization.name} members
              </Link>
            ))}
            <Link to="/account" className="py-2 text-muted hover:underline" aria-label={`Your account, ${account.displayName}`}>
              {account.displayName}
            </Link>
            <Button variant="secondary" disabled={logout.isPending} onClick={() => { logout.mutate(); }}>
              Sign out
            </Button>
          </nav>
        </div>
      </header>
      <main id="main" className="mx-auto max-w-6xl space-y-6 px-4 py-8">
        {!account.emailConfirmed && <UnconfirmedEmail account={account} />}
        {logout.isError && <ErrorNotice error={logout.error} />}
        <Outlet />
      </main>
    </div>
  );
}

function RequireSession() {
  const session = useSession();
  const location = useLocation();
  if (session.isPending) {
    return <Loading label="Loading Vilco…" />;
  }
  if (session.isError) {
    return (
      <main className="mx-auto max-w-md p-8">
        <ErrorNotice error={session.error} onRetry={() => void session.refetch()} />
      </main>
    );
  }
  return session.data === null ? (
    <Navigate to="/login" replace state={{ from: location.pathname }} />
  ) : (
    <AppShell account={session.data} />
  );
}

export function App() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route path="/register" element={<RegisterPage />} />
      <Route path="/forgot-password" element={<ForgotPasswordPage />} />
      <Route path="/reset-password" element={<ResetPasswordPage />} />
      <Route path="/confirm-email" element={<ConfirmEmailPage />} />
      <Route element={<RequireSession />}>
        <Route index element={<DashboardPage />} />
        <Route path="/projects/new" element={<NewProjectPage />} />
        <Route path="/projects/:projectId" element={<ProjectPage />} />
        <Route path="/projects/:projectId/analysis/:runId" element={<AnalysisPage />} />
        <Route path="/projects/:projectId/questions" element={<QuestionsPage />} />
        <Route path="/projects/:projectId/blueprints/:versionId" element={<BlueprintPage />} />
        <Route path="/projects/:projectId/generations/:generationId" element={<GenerationPage />} />
        <Route path="/projects/:projectId/changes/:changeId" element={<ChangePage />} />
        <Route path="/organizations/:organizationId/members" element={<MembersPage />} />
        <Route path="/organizations/:organizationId/usage" element={<UsagePage />} />
        <Route path="/organizations/:organizationId/ai" element={<AiConnectionPage />} />
        <Route path="/account" element={<AccountPage />} />
        <Route path="*" element={<PageHeading title="Page not found" />} />
      </Route>
    </Routes>
  );
}
