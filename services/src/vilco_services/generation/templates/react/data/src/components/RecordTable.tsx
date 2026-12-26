import { useCallback, useEffect, useState } from "react";
import { deleteRecord, listRecords, type RecordPage } from "../lib/api";
import { usesDemoData } from "../lib/config";
import { entities, type EntityName } from "../lib/entities";
import { ErrorMessage } from "./ErrorMessage";

function show(value: unknown): string {
  if (typeof value === "boolean") {
    return value ? "Yes" : "No";
  }
  return typeof value === "string" || typeof value === "number" ? String(value) : "–";
}

export function RecordTable({ entity, label, className = "" }: { entity: EntityName; label: string; className?: string }) {
  const [page, setPage] = useState<RecordPage<EntityName> | null>(null);
  const [error, setError] = useState<unknown>(null);
  const { fields, canDelete } = entities[entity];
  const rows = page?.items ?? null;

  const load = useCallback(async () => {
    try {
      setPage(await listRecords(entity));
      setError(null);
    } catch (failure) {
      setError(failure);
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
      setError(failure);
    }
  }

  return (
    <section aria-label={label} className={`rounded-control border border-line bg-surface ${className}`}>
      {error !== null && (
        <div className="px-4 pb-4 text-sm">
          <ErrorMessage error={error} />
          <button type="button" className="mt-2 font-medium underline" onClick={() => void load()}>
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
      {page !== null && page.totalCount > page.items.length && (
        <p className="border-t border-line p-3 text-sm">
          Showing the newest {page.items.length} of {page.totalCount}.
        </p>
      )}
    </section>
  );
}
