import { usesDemoData } from "./config";
import { entities, type EntityMap, type EntityName } from "./entities";
import { request } from "./request";

export type FieldValue = string | number | boolean | null;

export interface RecordPage<Name extends EntityName> {
  items: EntityMap[Name][];
  totalCount: number;
}

function readDemo<Name extends EntityName>(name: Name): EntityMap[Name][] {
  const stored = localStorage.getItem(`demo:${name}`);
  return stored === null ? [] : (JSON.parse(stored) as EntityMap[Name][]);
}

function writeDemo(name: EntityName, records: object[]) {
  localStorage.setItem(`demo:${name}`, JSON.stringify(records));
}

/** Returns the newest 100 records and how many there are in total. */
export async function listRecords<Name extends EntityName>(name: Name): Promise<RecordPage<Name>> {
  if (usesDemoData) {
    const items = readDemo(name);
    return { items, totalCount: items.length };
  }
  return (await request("GET", `${entities[name].path}?pageSize=100`)) as RecordPage<Name>;
}

export async function createRecord(name: EntityName, values: Record<string, FieldValue>): Promise<void> {
  if (usesDemoData) {
    writeDemo(name, [...readDemo(name), { ...values, id: crypto.randomUUID() }]);
  } else {
    await request("POST", entities[name].path, values);
  }
}

export async function deleteRecord(name: EntityName, id: string): Promise<void> {
  if (usesDemoData) {
    writeDemo(name, readDemo(name).filter((record) => record.id !== id));
  } else {
    await request("DELETE", `${entities[name].path}/${encodeURIComponent(id)}`);
  }
}
