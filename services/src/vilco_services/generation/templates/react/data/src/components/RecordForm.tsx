import { type ReactNode, type SubmitEvent, useState } from "react";
import { createRecord, usesDemoData } from "../lib/api";
import { entities, type EntityMap, type EntityName, type Field } from "../lib/entities";

function readValue(field: Field, form: FormData): string | number | boolean | null {
  const raw = form.get(field.name);
  if (field.type === "boolean") {
    return raw !== null;
  }
  const text = typeof raw === "string" ? raw.trim() : "";
  if (text === "") {
    return null;
  }
  return field.type === "integer" || field.type === "decimal" ? Number(text) : text;
}

export function RecordForm({ entity, className, children }: { entity: EntityName; className?: string; children: ReactNode }) {
  const [state, setState] = useState<{ status: "idle" | "saving" | "saved" | "failed"; message: string }>({
    status: "idle",
    message: "",
  });

  async function save(form: HTMLFormElement) {
    const data = new FormData(form);
    const values = Object.fromEntries(entities[entity].fields.map((field) => [field.name, readValue(field, data)]));
    setState({ status: "saving", message: "Saving…" });
    try {
      await createRecord(entity, values as Omit<EntityMap[EntityName], "id">);
      form.reset();
      setState({ status: "saved", message: usesDemoData ? "Saved in this browser only (demo data)." : "Saved." });
    } catch (error) {
      setState({ status: "failed", message: error instanceof Error ? error.message : "Saving failed." });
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
      <fieldset disabled={state.status === "saving"} className="contents">
        {children}
      </fieldset>
      <p role={state.status === "failed" ? "alert" : "status"} className="mt-3 text-sm">
        {state.message}
      </p>
    </form>
  );
}
