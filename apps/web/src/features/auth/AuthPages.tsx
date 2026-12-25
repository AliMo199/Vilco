import { useMutation, useQueryClient } from "@tanstack/react-query";
import { type ReactNode, type SubmitEvent, useState } from "react";
import { Link, Navigate, useLocation } from "react-router";
import { Button, ErrorNotice, Loading, Notice, TextField } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import { setSession, useSession } from "../../lib/session";
import type { Account } from "../../lib/types";

function readForm(event: SubmitEvent<HTMLFormElement>): Record<string, string> {
  event.preventDefault();
  const entries = [...new FormData(event.currentTarget)];
  return Object.fromEntries(entries.map(([name, value]) => [name, typeof value === "string" ? value : ""]));
}

function fieldErrors(error: unknown): Record<string, string | undefined> {
  return error instanceof ApiError ? error.fieldErrors : {};
}

/** Shows the summary only when no field on this form already explains the problem. */
function FormError({ error, fields }: { error: unknown; fields: string[] }) {
  if (error === null || fields.some((field) => fieldErrors(error)[field] !== undefined)) {
    return null;
  }
  return <ErrorNotice error={error} />;
}

function AuthLayout({ title, children, footer }: { title: string; children: ReactNode; footer?: ReactNode }) {
  return (
    <main className="mx-auto flex min-h-screen max-w-md flex-col justify-center px-4 py-10">
      <p className="mb-6 text-lg font-semibold tracking-tight text-accent">Vilco</p>
      <div className="space-y-5 rounded-lg border border-line bg-white p-6 sm:p-8">
        <h1 className="text-xl font-semibold">{title}</h1>
        {children}
      </div>
      {footer !== undefined && <div className="mt-5 text-sm text-muted">{footer}</div>}
    </main>
  );
}

const linkClass = "font-medium text-accent underline underline-offset-2";

function useSignIn(path: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (input: Record<string, string>) => api<Account>("POST", path, input),
    onSuccess: (account) => {
      setSession(client, account);
    },
  });
}

/** Sends signed-in users on to the page they first asked for. */
function RedirectWhenSignedIn({ children }: { children: ReactNode }) {
  const session = useSession();
  const location = useLocation();
  const state = location.state as { from?: string } | null;
  return session.data ? <Navigate to={state?.from ?? "/"} replace /> : children;
}

export function LoginPage() {
  const login = useSignIn("/auth/login");
  return (
    <RedirectWhenSignedIn>
      <AuthLayout
        title="Sign in"
        footer={
          <p>
            New to Vilco?{" "}
            <Link className={linkClass} to="/register">
              Create an account
            </Link>
          </p>
        }
      >
        <form
          className="space-y-4"
          onSubmit={(event) => {
            login.mutate(readForm(event));
          }}
        >
          <FormError error={login.error} fields={[]} />
          <TextField label="Email" name="email" type="email" autoComplete="username" required />
          <TextField label="Password" name="password" type="password" autoComplete="current-password" required />
          <Button type="submit" className="w-full" disabled={login.isPending}>
            {login.isPending ? "Signing in…" : "Sign in"}
          </Button>
          <p className="text-sm">
            <Link className={linkClass} to="/forgot-password">
              Forgot your password?
            </Link>
          </p>
        </form>
      </AuthLayout>
    </RedirectWhenSignedIn>
  );
}

export function RegisterPage() {
  const register = useSignIn("/auth/register");
  const errors = fieldErrors(register.error);
  return (
    <RedirectWhenSignedIn>
      <AuthLayout
        title="Create your account"
        footer={
          <p>
            Already registered?{" "}
            <Link className={linkClass} to="/login">
              Sign in
            </Link>
          </p>
        }
      >
        <form
          className="space-y-4"
          onSubmit={(event) => {
            register.mutate(readForm(event));
          }}
        >
          <FormError error={register.error} fields={["displayName", "email", "password", "organizationName"]} />
          <TextField label="Your name" name="displayName" autoComplete="name" required maxLength={100} error={errors.displayName} />
          <TextField label="Email" name="email" type="email" autoComplete="username" required error={errors.email} />
          <TextField
            label="Password"
            name="password"
            type="password"
            autoComplete="new-password"
            required
            minLength={12}
            maxLength={128}
            hint="At least 12 characters."
            error={errors.password}
          />
          <TextField
            label="Organization (optional)"
            name="organizationName"
            autoComplete="organization"
            maxLength={120}
            error={errors.organizationName}
          />
          <Button type="submit" className="w-full" disabled={register.isPending}>
            {register.isPending ? "Creating account…" : "Create account"}
          </Button>
        </form>
      </AuthLayout>
    </RedirectWhenSignedIn>
  );
}

export function ForgotPasswordPage() {
  const request = useMutation({
    mutationFn: (input: Record<string, string>) => api("POST", "/auth/forgot-password", input),
  });
  return (
    <AuthLayout
      title="Reset your password"
      footer={
        <Link className={linkClass} to="/login">
          Back to sign in
        </Link>
      }
    >
      {request.isSuccess ? (
        <Notice tone="success">If that address has an account, a reset link is on its way. It works for 2 hours.</Notice>
      ) : (
        <form
          className="space-y-4"
          onSubmit={(event) => {
            request.mutate(readForm(event));
          }}
        >
          <FormError error={request.error} fields={[]} />
          <TextField label="Email" name="email" type="email" autoComplete="username" required />
          <Button type="submit" className="w-full" disabled={request.isPending}>
            {request.isPending ? "Sending…" : "Send reset link"}
          </Button>
        </form>
      )}
    </AuthLayout>
  );
}

/** Reads the one-time link once, then removes it from the address bar and history. */
function useLinkCredentials() {
  const location = useLocation();
  const [credentials] = useState(() => {
    const values = new URLSearchParams(location.hash.slice(1));
    window.history.replaceState(window.history.state, "", location.pathname);
    return { userId: values.get("user") ?? "", token: values.get("token") ?? "" };
  });
  return credentials;
}

export function ResetPasswordPage() {
  const credentials = useLinkCredentials();
  const reset = useMutation({
    mutationFn: (input: Record<string, string>) => api("POST", "/auth/reset-password", { ...credentials, ...input }),
  });
  const errors = fieldErrors(reset.error);
  return (
    <AuthLayout
      title="Choose a new password"
      footer={
        <Link className={linkClass} to="/login">
          Back to sign in
        </Link>
      }
    >
      {reset.isSuccess ? (
        <Notice tone="success">Your password is changed. You can sign in now.</Notice>
      ) : (
        <form
          className="space-y-4"
          onSubmit={(event) => {
            reset.mutate(readForm(event));
          }}
        >
          <FormError error={reset.error} fields={["newPassword"]} />
          <TextField
            label="New password"
            name="newPassword"
            type="password"
            autoComplete="new-password"
            required
            minLength={12}
            maxLength={128}
            hint="At least 12 characters."
            error={errors.newPassword}
          />
          <Button type="submit" className="w-full" disabled={reset.isPending}>
            {reset.isPending ? "Saving…" : "Save password"}
          </Button>
        </form>
      )}
    </AuthLayout>
  );
}

export function ConfirmEmailPage() {
  const credentials = useLinkCredentials();
  const client = useQueryClient();
  const confirm = useMutation({
    mutationFn: () => api("POST", "/auth/confirm-email", credentials),
    onSuccess: () => client.invalidateQueries({ queryKey: ["session"] }),
  });
  return (
    <AuthLayout title="Confirm your email">
      {confirm.isPending && <Loading label="Confirming…" />}
      {confirm.isError && <ErrorNotice error={confirm.error} />}
      {confirm.isSuccess ? (
        <Notice tone="success">Your email address is confirmed.</Notice>
      ) : (
        <Button
          className="w-full"
          disabled={confirm.isPending}
          onClick={() => {
            confirm.mutate();
          }}
        >
          Confirm email address
        </Button>
      )}
      <p className="text-sm">
        <Link className={linkClass} to="/">
          Continue to Vilco
        </Link>
      </p>
    </AuthLayout>
  );
}
