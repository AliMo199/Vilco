import { type ReactNode, type SubmitEvent, useState } from "react";
import { createRecord, type FieldValue } from "../lib/api";
import { usesDemoData } from "../lib/config";
import { entities, type EntityName, type Field } from "../lib/entities";
import { ErrorMessage } from "./ErrorMessage";

function readValue(field: Field, form: FormData): FieldValue {
  const raw = form.get(field.name);
  if (field.type === "boolean") {
    return raw !== null;
  }
  const text = typeof raw === "string" ? raw.trim() : "";
  if (text === "") {
    return null;
  }
  if (field.type === "datetime") {
    return new Date(text).toISOString();
  }
  return field.type === "integer" || field.type === "decimal" ? Number(text) : text;
}

export function RecordForm({ entity, className, children }: { entity: EntityName; className?: string; children: ReactNode }) {
  const [status, setStatus] = useState<"idle" | "saving" | "saved">("idle");
  const [error, setError] = useState<unknown>(null);
  const { fields } = entities[entity];

  async function save(form: HTMLFormElement) {
    const data = new FormData(form);
    const values = Object.fromEntries(fields.map((field) => [field.name, readValue(field, data)]));
    setStatus("saving");
    setError(null);
    try {
      await createRecord(entity, values);
      form.reset();
      setStatus("saved");
    } catch (failure) {
      setError(failure);
      setStatus("idle");
    }
  }

  return (
    <form
      className={className}
      onSubmit={(event: SubmitEvent<HTMLFormElement>) => {
        event.preventDefault();
        void save(event.currentTarget);
      }}
    >
      <fieldset disabled={status === "saving"} className="contents">
        {children}
      </fieldset>
      <p role="status" className="mt-3 text-sm">
        {status === "saving" && "Saving…"}
        {status === "saved" && (usesDemoData ? "Saved in this browser only (demo data)." : "Saved.")}
      </p>
      {error !== null && (
        <ErrorMessage error={error} labels={Object.fromEntries(fields.map((field) => [field.name, field.label]))} />
      )}
    </form>
  );
}
