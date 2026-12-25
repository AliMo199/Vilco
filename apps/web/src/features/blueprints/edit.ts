import type { BlueprintDocument, BlueprintEdit, BlueprintEntity, BlueprintOperation } from "../../lib/types";

export const actions: Record<string, { label: string; method: string; suffix: string }> = {
  list: { label: "List", method: "GET", suffix: "" },
  get: { label: "View one", method: "GET", suffix: "/{id}" },
  create: { label: "Create", method: "POST", suffix: "" },
  update: { label: "Change", method: "PUT", suffix: "/{id}" },
  delete: { label: "Delete", method: "DELETE", suffix: "/{id}" },
};

export function toEdit(document: BlueprintDocument): BlueprintEdit {
  const { application, routes, dataModel, api, target } = document;
  return { application, scope: target.scope, routes, dataModel, api };
}

function basePath(entity: BlueprintEntity, operations: BlueprintOperation[]): string {
  const existing = operations.find((operation) => operation.entityId === entity.id);
  if (existing !== undefined) {
    return existing.path.replace("/{id}", "");
  }
  const slug = entity.name.replaceAll(/([a-z0-9])([A-Z])/g, "$1-$2").toLowerCase();
  return `/api/${slug}s`;
}

export function toggleOperation(edit: BlueprintEdit, entity: BlueprintEntity, action: string): BlueprintEdit {
  const { operations } = edit.api;
  const id = `${entity.id}:${action}`;
  const definition = actions[action];
  if (definition === undefined) {
    return edit;
  }
  const next = operations.some((operation) => operation.id === id)
    ? operations.filter((operation) => operation.id !== id)
    : [
        ...operations,
        {
          id,
          entityId: entity.id,
          action,
          method: definition.method,
          path: basePath(entity, operations) + definition.suffix,
          // The safer default when nothing else says who may use this record.
          access: operations.find((operation) => operation.entityId === entity.id)?.access ?? "authenticated",
        },
      ];
  return { ...edit, api: { operations: next } };
}

export function setAccess(edit: BlueprintEdit, entityId: string, access: string): BlueprintEdit {
  const operations = edit.api.operations.map((operation) =>
    operation.entityId === entityId ? { ...operation, access } : operation,
  );
  return { ...edit, api: { operations } };
}

export function changeEntity(
  edit: BlueprintEdit,
  entityId: string,
  change: (entity: BlueprintEntity) => BlueprintEntity,
): BlueprintEdit {
  const entities = edit.dataModel.entities.map((entity) => (entity.id === entityId ? change(entity) : entity));
  return { ...edit, dataModel: { entities } };
}

export function addEntity(edit: BlueprintEdit): BlueprintEdit {
  const used = new Set(edit.dataModel.entities.flatMap((entity) => [entity.id, `entity:${entity.name}`]));
  let number = 1;
  while (used.has(`entity:Record${number}`)) {
    number += 1;
  }
  const name = `Record${number}`;
  const entity: BlueprintEntity = {
    id: `entity:${name}`,
    name,
    label: `Record ${number}`,
    fields: [{ name: "title", label: "Title", type: "string", required: true }],
  };
  return toggleOperation({ ...edit, dataModel: { entities: [...edit.dataModel.entities, entity] } }, entity, "list");
}

export function removeEntity(edit: BlueprintEdit, entityId: string): BlueprintEdit {
  return {
    ...edit,
    dataModel: { entities: edit.dataModel.entities.filter((entity) => entity.id !== entityId) },
    api: { operations: edit.api.operations.filter((operation) => operation.entityId !== entityId) },
  };
}
