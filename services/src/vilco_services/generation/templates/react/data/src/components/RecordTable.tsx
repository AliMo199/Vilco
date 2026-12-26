import { useCallback, useEffect, useState } from "react";
import { deleteRecord, listRecords, usesDemoData } from "../lib/api";
import { entities, type EntityMap, type EntityName } from "../lib/entities";

type Row = EntityMap[EntityName];

function show(value: unknown): string {
  if (typeof value === "boolean") {
    return value ? "Yes" : "No";
  }
  return typeof value === "string" || typeof value === "number" ? String(value) : "–";
}

export function RecordTable({ entity, label, className = "" }: { entity: EntityName; label: string; className?: string }) {
  const [rows, setRows] = useState<Row[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const { fields, canDelete } = entities[entity];

  const load = useCallback(async () => {
    try {
      setRows(await listRecords(entity));
      setError(null);
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Loading failed.");
    }
  }, [entity]);

  useEffect(() => {
    // Starts after the first paint, so the loading state is shown.
    const timer = setTimeout(() => void load(), 0);
    return () => {
      clearTimeout(timer);
    };
  }, [load]);

  async function remove(id: string) {
    try {
      await deleteRecord(entity, id);
      await load();
    } catch (failure) {
      setError(failure instanceof Error ? failure.message : "Deleting failed.");
    }
  }

  return (
    <section aria-label={label} className={`rounded-control border border-line bg-surface ${className}`}>
      {error !== null && (
        <div role="alert" className="p-4 text-sm">
          {error}{" "}
          <button type="button" className="font-medium underline" onClick={() => void load()}>
            Try again
          </button>
        </div>
      )}
      {rows === null && error === null && <p className="p-4 text-sm">Loading…</p>}
      {rows?.length === 0 && (
        <p className="p-4 text-sm">Nothing here yet.{usesDemoData && " Demo data is kept in this browser only."}</p>
      )}
      {rows !== null && rows.length > 0 && (
        // Wide tables scroll sideways, so the area must be reachable by keyboard.
        <div tabIndex={0} role="group" aria-label={`${label}, table`} className="overflow-x-auto">
          <table className="w-full text-left text-sm">
            <thead>
              <tr className="border-b border-line">
                {fields.map((field) => (
                  <th key={field.name} scope="col" className="p-3 font-medium">
                    {field.label}
                  </th>
                ))}
                {canDelete && (
                  <th scope="col" className="p-3">
                    <span className="sr-only">Actions</span>
                  </th>
                )}
              </tr>
            </thead>
            <tbody>
              {rows.map((row) => (
                <tr key={row.id} className="border-b border-line last:border-0">
                  {fields.map((field) => (
                    <td key={field.name} className="p-3">
                      {show(Object.entries(row).find(([name]) => name === field.name)?.[1])}
                    </td>
                  ))}
                  {canDelete && (
                    <td className="p-3">
                      <button type="button" className="font-medium underline" onClick={() => void remove(row.id)}>
                        Delete
                      </button>
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
