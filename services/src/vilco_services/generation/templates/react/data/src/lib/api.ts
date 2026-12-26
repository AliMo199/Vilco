import { entities, type EntityMap, type EntityName } from "./entities";

const apiUrl = (import.meta.env.VITE_API_URL as string | undefined) ?? "";

/** Without a backend address, records are kept in this browser only. */
export const usesDemoData = apiUrl === "";

type Values<Name extends EntityName> = Omit<EntityMap[Name], "id">;

function readDemo<Name extends EntityName>(name: Name): EntityMap[Name][] {
  const stored = localStorage.getItem(`demo:${name}`);
  return stored === null ? [] : (JSON.parse(stored) as EntityMap[Name][]);
}

function writeDemo<Name extends EntityName>(name: Name, records: EntityMap[Name][]) {
  localStorage.setItem(`demo:${name}`, JSON.stringify(records));
}

async function request(method: string, path: string, body?: unknown): Promise<unknown> {
  const response = await fetch(`${apiUrl}${path}`, {
    method,
    credentials: "include",
    headers: { "Content-Type": "application/json" },
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  });
  if (!response.ok) {
    throw new Error(`The server answered with status ${response.status}.`);
  }
  const text = await response.text();
  return text === "" ? undefined : JSON.parse(text);
}

export async function listRecords<Name extends EntityName>(name: Name): Promise<EntityMap[Name][]> {
  return usesDemoData ? readDemo(name) : ((await request("GET", entities[name].path)) as EntityMap[Name][]);
}

export async function createRecord<Name extends EntityName>(name: Name, values: Values<Name>): Promise<void> {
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
