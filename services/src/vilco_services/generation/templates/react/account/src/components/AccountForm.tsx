import { type ReactNode, type SubmitEvent, useState } from "react";
import { useNavigate } from "react-router";
import { register, signIn } from "../lib/account";
import { afterSignInPath } from "../lib/config";
import { ErrorMessage } from "./ErrorMessage";

const labels = { email: "Email", password: "Password", displayName: "Name" };

export function AccountForm({ kind, className, children }: {
  kind: "signIn" | "register";
  className?: string;
  children: ReactNode;
}) {
  const navigate = useNavigate();
  const [isSending, setIsSending] = useState(false);
  const [error, setError] = useState<unknown>(null);

  async function send(form: HTMLFormElement) {
    const data = new FormData(form);
    const read = (name: string) => {
      const value = data.get(name);
      return typeof value === "string" ? value : "";
    };
    setIsSending(true);
    setError(null);
    try {
      const credentials = { email: read("email"), password: read("password") };
      await (kind === "signIn" ? signIn(credentials) : register({ ...credentials, displayName: read("displayName") }));
      await navigate(afterSignInPath);
    } catch (failure) {
      setError(failure);
    } finally {
      setIsSending(false);
    }
  }

  return (
    <form
      className={className}
      onSubmit={(event: SubmitEvent<HTMLFormElement>) => {
        event.preventDefault();
        void send(event.currentTarget);
      }}
    >
      <fieldset disabled={isSending} className="contents">
        {children}
      </fieldset>
      {error !== null && <ErrorMessage error={error} labels={labels} />}
    </form>
  );
}
