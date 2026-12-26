import { useEffect, useState } from "react";
import { AccountForm } from "../../components/AccountForm";
import { ErrorMessage } from "../../components/ErrorMessage";
import { Button, TextField } from "../../design-system/controls";
import { type Account, readAccount, signOut } from "../../lib/account";

/** Not part of the design. It makes sure that people can always sign in, register and sign out. */
export function AccountPage() {
  const [account, setAccount] = useState<Account | null>(null);
  const [isNew, setIsNew] = useState(false);
  const [error, setError] = useState<unknown>(null);

  useEffect(() => {
    readAccount().then(setAccount, setError);
  }, []);

  return (
    <main className="min-h-screen bg-page px-4 py-16 text-ink">
      <div className="mx-auto max-w-sm rounded-panel border border-line bg-surface p-6">
        <h1 className="text-xl font-semibold">Your account</h1>
        {error !== null && <ErrorMessage error={error} />}
        {account === null ? (
          <>
            <AccountForm key={isNew ? "register" : "signIn"} kind={isNew ? "register" : "signIn"} className="mt-6 space-y-4">
              {isNew && <TextField label="Name (optional)" name="displayName" autoComplete="name" maxLength={100} />}
              <TextField label="Email" name="email" type="email" autoComplete="username" required />
              <TextField
                label={isNew ? "Password (at least 12 characters)" : "Password"}
                name="password"
                type="password"
                autoComplete={isNew ? "new-password" : "current-password"}
                required
              />
              <Button type="submit" className="w-full rounded-control bg-accent text-white">
                {isNew ? "Create account" : "Sign in"}
              </Button>
            </AccountForm>
            <button
              type="button"
              className="mt-4 text-sm underline"
              onClick={() => {
                setIsNew(!isNew);
              }}
            >
              {isNew ? "I already have an account" : "Create an account"}
            </button>
          </>
        ) : (
          <>
            <p className="mt-4 text-sm">Signed in as {account.displayName ?? account.email}</p>
            <Button
              className="mt-4 rounded-control border border-line bg-white text-slate-900"
              onClick={() => {
                signOut().then(() => {
                  setAccount(null);
                }, setError);
              }}
            >
              Sign out
            </Button>
          </>
        )}
      </div>
    </main>
  );
}
