import { useMutation } from "@tanstack/react-query";
import { type ReactNode, type SubmitEvent, useState } from "react";
import { ApiError } from "../lib/api";
import { Button, ErrorNotice, TextField } from "./ui";

interface DeleteFormProps {
  heading: string;
  buttonLabel: string;
  /** What will be gone. */
  children: ReactNode;
  field: { name: string; label: string; type?: string; autoComplete?: string };
  onDelete: (value: string) => Promise<unknown>;
  onDeleted: () => unknown;
}

/** Deleting for good takes two steps, and the second one needs a name or password. */
export function DeleteForm({ heading, buttonLabel, children, field, onDelete, onDeleted }: DeleteFormProps) {
  const [open, setOpen] = useState(false);
  const remove = useMutation({ mutationFn: onDelete, onSuccess: onDeleted });
  const fieldError = remove.error instanceof ApiError ? remove.error.fieldErrors[field.name] : undefined;

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    remove.mutate(new FormData(event.currentTarget).get(field.name) as string);
  }

  if (!open) {
    return (
      <Button variant="danger" onClick={() => { setOpen(true); }}>
        {buttonLabel}
      </Button>
    );
  }
  return (
    <section aria-label={heading} className="max-w-xl space-y-4 rounded-lg border border-red-300 bg-white p-5">
      <h2 className="text-lg font-semibold">{heading}</h2>
      <div className="space-y-2 text-sm">{children}</div>
      {remove.isError && fieldError === undefined && <ErrorNotice error={remove.error} />}
      <form className="space-y-4" onSubmit={submit}>
        <TextField
          label={field.label}
          name={field.name}
          type={field.type ?? "text"}
          autoComplete={field.autoComplete ?? "off"}
          required
          error={fieldError}
        />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" variant="danger" disabled={remove.isPending}>
            Delete for good
          </Button>
          <Button variant="secondary" onClick={() => { setOpen(false); }}>
            Keep
          </Button>
        </div>
      </form>
    </section>
  );
}
