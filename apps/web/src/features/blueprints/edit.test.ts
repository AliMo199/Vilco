import { describe, expect, it } from "vitest";
import type { BlueprintEdit } from "../../lib/types";
import { addEntity, removeEntity, setAccess, toggleOperation } from "./edit";

const empty: BlueprintEdit = {
  application: { name: "Shop", description: "", kind: "web_app", locale: null },
  scope: "fullstack",
  routes: [],
  dataModel: { entities: [] },
  api: { operations: [] },
};

describe("blueprint editing", () => {
  it("adds records with unique names and a safe default access", () => {
    const edit = addEntity(addEntity(empty));
    expect(edit.dataModel.entities.map((entity) => entity.name)).toEqual(["Record1", "Record2"]);
    expect(edit.api.operations.map((operation) => operation.access)).toEqual(["authenticated", "authenticated"]);
  });

  it("keeps the path and access of a record when operations are added", () => {
    let edit = setAccess(addEntity(empty), "entity:Record1", "owner");
    const entity = edit.dataModel.entities[0];
    if (entity === undefined) {
      throw new Error("No record was added.");
    }
    edit = toggleOperation(edit, { ...entity, name: "Renamed" }, "delete");
    expect(edit.api.operations[1]).toMatchObject({ method: "DELETE", path: "/api/record1s/{id}", access: "owner" });
    expect(toggleOperation(edit, entity, "delete").api.operations).toHaveLength(1);
  });

  it("removes the operations of a removed record", () => {
    expect(removeEntity(addEntity(empty), "entity:Record1")).toEqual(empty);
  });
});
