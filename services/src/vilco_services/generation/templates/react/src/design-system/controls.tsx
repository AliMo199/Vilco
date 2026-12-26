import { type ComponentProps, useId } from "react";

export function Button({ type = "button", className = "", ...props }: ComponentProps<"button">) {
  return (
    <button
      type={type}
      className={`inline-flex min-h-10 items-center justify-center px-4 text-sm font-medium hover:brightness-95 disabled:opacity-60 ${className}`}
      {...props}
    />
  );
}

const controlClass = "min-h-10 w-full rounded-control border border-line bg-white px-3 py-2 text-sm text-slate-900";

interface LabelProps {
  label: string;
  /** For fields that had no visible label in the design. Screen readers still announce it. */
  hideLabel?: boolean;
}

function labelClass(hideLabel: boolean | undefined): string {
  return hideLabel === true ? "sr-only" : "mb-1.5 block text-sm font-medium";
}

export function TextField({ label, hideLabel, className = "", ...props }: LabelProps & ComponentProps<"input">) {
  const id = useId();
  return (
    <div className={className}>
      <label htmlFor={id} className={labelClass(hideLabel)}>
        {label}
      </label>
      <input id={id} className={controlClass} {...props} />
    </div>
  );
}

export function TextArea({ label, hideLabel, className = "", ...props }: LabelProps & ComponentProps<"textarea">) {
  const id = useId();
  return (
    <div className={className}>
      <label htmlFor={id} className={labelClass(hideLabel)}>
        {label}
      </label>
      <textarea id={id} rows={4} className={controlClass} {...props} />
    </div>
  );
}

/** The design does not show the choices, so the list starts empty. Add them where the field is used. */
export function SelectField({
  label,
  hideLabel,
  className = "",
  options = [],
  ...props
}: LabelProps & ComponentProps<"select"> & { options?: string[] }) {
  const id = useId();
  return (
    <div className={className}>
      <label htmlFor={id} className={labelClass(hideLabel)}>
        {label}
      </label>
      <select id={id} className={controlClass} {...props}>
        <option value="">Choose…</option>
        {options.map((option) => (
          <option key={option}>{option}</option>
        ))}
      </select>
    </div>
  );
}

export function CheckField({ label, className = "", type = "checkbox", ...props }: LabelProps & ComponentProps<"input">) {
  return (
    <label className={`flex min-h-6 items-center gap-2 text-sm ${className}`}>
      <input type={type} className="size-4" {...props} />
      {label}
    </label>
  );
}

/** Marks where a picture or chart belongs. Design files are not part of the generated project. */
export function Placeholder({ label, className = "" }: { label: string; className?: string }) {
  return (
    <div
      role="img"
      aria-label={label}
      className={`flex items-center justify-center rounded-control bg-slate-200 p-2 text-center text-sm text-slate-700 ${className}`}
    >
      <span aria-hidden="true">{label}</span>
    </div>
  );
}
