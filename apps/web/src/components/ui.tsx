import { type ComponentProps, type ReactNode, useId } from "react";
import { ApiError, errorMessage } from "../lib/api";

const buttonStyles = {
  primary: "bg-accent text-white hover:bg-accent-strong",
  secondary: "border border-line bg-white text-ink hover:border-accent",
  danger: "border border-red-300 bg-white text-red-800 hover:bg-red-50",
};

export type ButtonVariant = keyof typeof buttonStyles;

export function buttonClass(variant: ButtonVariant = "primary"): string {
  return `inline-flex min-h-10 items-center justify-center rounded-md px-4 text-sm font-medium transition-colors motion-reduce:transition-none disabled:cursor-not-allowed disabled:opacity-60 ${buttonStyles[variant]}`;
}

export function Button({
  variant = "primary",
  type = "button",
  className = "",
  ...props
}: ComponentProps<"button"> & { variant?: ButtonVariant }) {
  return <button type={type} className={`${buttonClass(variant)} ${className}`} {...props} />;
}

const controlClass =
  "min-h-10 w-full rounded-md border border-slate-400 bg-white px-3 py-2 text-sm aria-invalid:border-red-600";

interface FieldProps {
  label: string;
  hint?: string | undefined;
  error?: string | undefined;
}

function FieldFrame({ id, label, hint, error, children }: FieldProps & { id: string; children: ReactNode }) {
  return (
    <div className="space-y-1.5">
      <label htmlFor={id} className="block text-sm font-medium">
        {label}
      </label>
      {children}
      {hint !== undefined && (
        <p id={`${id}-hint`} className="text-sm text-muted">
          {hint}
        </p>
      )}
      {error !== undefined && (
        <p id={`${id}-error`} className="text-sm text-red-700">
          {error}
        </p>
      )}
    </div>
  );
}

function describe(id: string, { hint, error }: Pick<FieldProps, "hint" | "error">) {
  const ids = [hint !== undefined && `${id}-hint`, error !== undefined && `${id}-error`].filter(Boolean);
  return { id, "aria-invalid": error !== undefined, "aria-describedby": ids.join(" ") || undefined };
}

export function TextField({ label, hint, error, ...props }: FieldProps & ComponentProps<"input">) {
  const id = useId();
  return (
    <FieldFrame id={id} label={label} hint={hint} error={error}>
      <input className={controlClass} {...props} {...describe(id, { hint, error })} />
    </FieldFrame>
  );
}

export function TextArea({ label, hint, error, ...props }: FieldProps & ComponentProps<"textarea">) {
  const id = useId();
  return (
    <FieldFrame id={id} label={label} hint={hint} error={error}>
      <textarea className={controlClass} rows={3} {...props} {...describe(id, { hint, error })} />
    </FieldFrame>
  );
}

export function SelectField({ label, hint, error, ...props }: FieldProps & ComponentProps<"select">) {
  const id = useId();
  return (
    <FieldFrame id={id} label={label} hint={hint} error={error}>
      <select className={controlClass} {...props} {...describe(id, { hint, error })} />
    </FieldFrame>
  );
}

const noticeStyles = {
  error: "border-red-300 bg-red-50 text-red-900",
  success: "border-emerald-300 bg-emerald-50 text-emerald-900",
  info: "border-blue-200 bg-blue-50 text-blue-950",
};

export function Notice({ tone, children }: { tone: keyof typeof noticeStyles; children: ReactNode }) {
  return (
    <div
      role={tone === "error" ? "alert" : "status"}
      className={`rounded-md border px-4 py-3 text-sm ${noticeStyles[tone]}`}
    >
      {children}
    </div>
  );
}

export function ErrorNotice({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  const correlationId =
    error instanceof ApiError && error.status >= 500 ? error.correlationId : undefined;
  return (
    <Notice tone="error">
      <p>{errorMessage(error)}</p>
      {correlationId !== undefined && <p className="mt-1 text-xs">Reference: {correlationId}</p>}
      {onRetry !== undefined && (
        <button type="button" className="mt-2 font-medium underline" onClick={onRetry}>
          Try again
        </button>
      )}
    </Notice>
  );
}

export function Loading({ label }: { label: string }) {
  return (
    <p role="status" className="py-10 text-center text-sm text-muted">
      {label}
    </p>
  );
}

const badgeStyles = {
  neutral: "bg-slate-100 text-slate-800",
  active: "bg-blue-100 text-blue-900",
  good: "bg-emerald-100 text-emerald-900",
  bad: "bg-red-100 text-red-900",
};

export function Badge({ tone, children }: { tone: keyof typeof badgeStyles; children: ReactNode }) {
  return (
    <span className={`inline-flex rounded-full px-2.5 py-0.5 text-xs font-medium ${badgeStyles[tone]}`}>
      {children}
    </span>
  );
}

export function PageHeading({ title, children }: { title: string; children?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-center justify-between gap-4">
      <h1 className="text-2xl font-semibold tracking-tight">{title}</h1>
      {children}
    </div>
  );
}
