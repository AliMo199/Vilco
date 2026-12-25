import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { type SubmitEvent, useState } from "react";
import { Badge, Button, ErrorNotice, Loading, Notice, SelectField, TextArea, TextField } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import type { Bounds, ContentLink, DesignElement, ReviewStatus, ScreenDetail, ScreenSummary } from "../../lib/types";
import { elementTypes, evidenceLabels, reviewLabels, typeLabel } from "./labels";

const outlineStyles: Record<ReviewStatus, string> = {
  Pending: "border-blue-600",
  Accepted: "border-emerald-600",
  Rejected: "border-red-600 border-dashed opacity-60",
  NeedsClarification: "border-amber-600",
};

interface PixelBox {
  left: number;
  top: number;
  width: number;
  height: number;
}

export function toPixels(bounds: Bounds, screen: { width: number; height: number }): PixelBox {
  return {
    left: Math.round(bounds.x * screen.width),
    top: Math.round(bounds.y * screen.height),
    width: Math.round(bounds.width * screen.width),
    height: Math.round(bounds.height * screen.height),
  };
}

/** Keeps the measured fractions when the user did not touch the numbers, so saving is not an edit. */
export function toBounds(box: PixelBox, original: Bounds, screen: { width: number; height: number }): Bounds {
  const before = toPixels(original, screen);
  const unchanged = (["left", "top", "width", "height"] as const).every((side) => before[side] === box[side]);
  return unchanged
    ? original
    : {
        x: box.left / screen.width,
        y: box.top / screen.height,
        width: box.width / screen.width,
        height: box.height / screen.height,
      };
}

function ScreenImage({ projectId, screen, elements, selectedId, onSelect }: {
  projectId: string;
  screen: ScreenSummary;
  elements: DesignElement[];
  selectedId: string | null;
  onSelect: (id: string) => void;
}) {
  const link = useQuery({
    queryKey: ["content-link", screen.assetId, "Normalized"],
    queryFn: () =>
      api<ContentLink>("POST", `/projects/${projectId}/design-assets/${screen.assetId}/content-link?variant=Normalized`),
    staleTime: 4 * 60_000,
  });
  // Small elements go last, so they stay clickable on top of their containers.
  const ordered = elements.toSorted((a, b) => b.bounds.width * b.bounds.height - a.bounds.width * a.bounds.height);
  return (
    <div className="max-h-[75vh] overflow-auto rounded-lg border border-line bg-slate-100">
      <div className="relative" style={{ aspectRatio: `${screen.width} / ${screen.height}` }}>
        {link.data !== undefined && (
          <img src={link.data.url} alt={`The ${screen.name} screen`} className="absolute inset-0 size-full" />
        )}
        {link.isError && <p className="p-4 text-sm">The image is no longer available.</p>}
        {/* A pointer shortcut. The element list offers the same choices to everyone. */}
        <div aria-hidden="true">
          {ordered.map((element) => (
            <button
              key={element.id}
              type="button"
              tabIndex={-1}
              title={`${typeLabel(element.type)}: ${element.name}`}
              className={`absolute border-2 hover:bg-blue-500/15 ${outlineStyles[element.reviewStatus]} ${element.id === selectedId ? "z-10 bg-blue-500/25 ring-2 ring-accent" : ""}`}
              style={{
                left: `${element.bounds.x * 100}%`,
                top: `${element.bounds.y * 100}%`,
                width: `${element.bounds.width * 100}%`,
                height: `${element.bounds.height * 100}%`,
              }}
              onClick={() => { onSelect(element.id); }}
            />
          ))}
        </div>
      </div>
    </div>
  );
}

const newBounds: Bounds = { x: 0.4, y: 0.4, width: 0.2, height: 0.1 };

function ElementForm({ url, element, screen, editable, onSaved }: {
  url: string;
  element: DesignElement | null;
  screen: ScreenSummary;
  editable: boolean;
  onSaved: (saved: DesignElement) => Promise<void>;
}) {
  const save = useMutation({
    mutationFn: (body: unknown) =>
      element === null
        ? api<DesignElement>("POST", `${url}/elements`, body)
        : api<DesignElement>("PUT", `${url}/elements/${element.id}`, body),
    onSuccess: onSaved,
  });
  const errors: Record<string, string | undefined> = save.error instanceof ApiError ? save.error.fieldErrors : {};
  const original = element?.bounds ?? newBounds;
  const pixels = toPixels(original, screen);

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget, event.nativeEvent.submitter);
    const number = (name: string) => Number(form.get(name));
    save.mutate({
      type: form.get("type"),
      name: form.get("name"),
      text: form.get("text"),
      bounds: toBounds(
        { left: number("left"), top: number("top"), width: number("width"), height: number("height") },
        original,
        screen,
      ),
      reviewStatus: form.get("reviewStatus"),
      rowVersion: element?.rowVersion,
    });
  }

  return (
    <form className="space-y-4 rounded-lg border border-line bg-white p-4" onSubmit={submit}>
      <div className="space-y-1">
        <h3 className="font-semibold">{element === null ? "Add a missing element" : element.name}</h3>
        {element !== null && (
          <p className="text-sm text-muted">
            {evidenceLabels[element.evidenceStatus]}
            {element.confidence !== null && ` · ${element.confidence} confidence`}
          </p>
        )}
      </div>
      {save.isError && (Object.keys(errors).length === 0 || errors.bounds !== undefined) && (
        <ErrorNotice error={save.error} />
      )}
      <fieldset disabled={!editable || save.isPending} className="space-y-4">
        <SelectField label="Type" name="type" defaultValue={element?.type ?? "button"} error={errors.type}>
          {elementTypes.map((type) => (
            <option key={type} value={type}>
              {typeLabel(type)}
            </option>
          ))}
        </SelectField>
        <TextField label="Element name" name="name" required maxLength={120} defaultValue={element?.name} error={errors.name} />
        <TextArea label="Visible text" name="text" maxLength={2000} rows={2} defaultValue={element?.text ?? ""} error={errors.text} />
        <details>
          <summary className="cursor-pointer text-sm font-medium">Position and size (pixels)</summary>
          <div className="mt-3 grid grid-cols-2 gap-3">
            <TextField label="Left" name="left" type="number" min={0} max={screen.width} required defaultValue={pixels.left} />
            <TextField label="Top" name="top" type="number" min={0} max={screen.height} required defaultValue={pixels.top} />
            <TextField label="Width" name="width" type="number" min={1} max={screen.width} required defaultValue={pixels.width} />
            <TextField label="Height" name="height" type="number" min={1} max={screen.height} required defaultValue={pixels.height} />
          </div>
        </details>
        {editable && (
          <div className="flex flex-wrap gap-2">
            <Button type="submit" name="reviewStatus" value="Accepted">
              {element === null ? "Add element" : "Accept"}
            </Button>
            {element !== null && (
              <>
                <Button type="submit" variant="secondary" name="reviewStatus" value="NeedsClarification">
                  Unsure
                </Button>
                <Button type="submit" variant="danger" name="reviewStatus" value="Rejected">
                  Reject
                </Button>
              </>
            )}
          </div>
        )}
      </fieldset>
    </form>
  );
}

export function ScreenReview({ projectId, runId, screen, editable }: {
  projectId: string;
  runId: string;
  screen: ScreenSummary;
  editable: boolean;
}) {
  const client = useQueryClient();
  const url = `/projects/${projectId}/analysis/${runId}/screens/${screen.id}`;
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [onlyPending, setOnlyPending] = useState(false);
  const detail = useQuery({ queryKey: ["screen", screen.id], queryFn: () => api<ScreenDetail>("GET", url) });
  const refresh = () =>
    Promise.all([
      client.invalidateQueries({ queryKey: ["screen", screen.id] }),
      client.invalidateQueries({ queryKey: ["run", runId] }),
    ]);
  const acceptAll = useMutation({ mutationFn: () => api("POST", `${url}/accept-remaining`), onSuccess: refresh });
  const rename = useMutation({ mutationFn: (body: unknown) => api("PUT", url, body), onSuccess: refresh });

  if (detail.isPending) {
    return <Loading label="Loading screen…" />;
  }
  if (detail.isError) {
    return <ErrorNotice error={detail.error} onRetry={() => void detail.refetch()} />;
  }

  const { elements, warnings, rowVersion } = detail.data;
  const pending = elements.filter((element) => element.reviewStatus === "Pending");
  const listed = onlyPending ? pending : elements;
  const selected = elements.find((element) => element.id === selectedId);

  function select(id: string) {
    setSelectedId(id);
    setAdding(false);
  }

  return (
    <div className="space-y-5">
      <form
        key={rowVersion}
        className="flex flex-wrap items-end gap-3"
        onSubmit={(event) => {
          event.preventDefault();
          const form = new FormData(event.currentTarget);
          rename.mutate({ ...Object.fromEntries(form), reviewStatus: "Accepted", rowVersion });
        }}
      >
        <div className="w-full sm:w-64">
          <TextField label="Screen name" name="name" required maxLength={120} disabled={!editable} defaultValue={detail.data.screen.name} />
        </div>
        <div className="min-w-0 grow">
          <TextField label="Purpose" name="purpose" maxLength={500} disabled={!editable} defaultValue={detail.data.screen.purpose} />
        </div>
        {editable && (
          <Button type="submit" variant="secondary" disabled={rename.isPending}>
            Save screen
          </Button>
        )}
      </form>
      {rename.isError && <ErrorNotice error={rename.error} />}
      {acceptAll.isError && <ErrorNotice error={acceptAll.error} />}
      {warnings.length > 0 && (
        <Notice tone="info">
          <ul className="space-y-1">
            {warnings.map((warning) => (
              <li key={warning}>{warning}</li>
            ))}
          </ul>
        </Notice>
      )}
      <div className="grid items-start gap-5 lg:grid-cols-[minmax(0,1fr)_22rem]">
        <ScreenImage projectId={projectId} screen={screen} elements={elements} selectedId={selectedId} onSelect={select} />
        <div className="min-w-0 space-y-4">
          {(adding || selected !== undefined) && (
            <ElementForm
              key={adding ? "new" : `${selected?.id ?? ""}-${selected?.rowVersion ?? ""}`}
              url={url}
              element={adding ? null : (selected ?? null)}
              screen={screen}
              editable={editable}
              onSaved={async (saved) => {
                await refresh();
                // Moves on to the next unreviewed element, so a review needs few clicks.
                const next = pending.find((element) => element.id !== saved.id);
                setAdding(false);
                setSelectedId(adding ? saved.id : (next?.id ?? saved.id));
              }}
            />
          )}
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h3 className="font-semibold">Elements ({elements.length})</h3>
            <label className="flex min-h-10 items-center gap-2 text-sm">
              <input
                type="checkbox"
                className="size-4"
                checked={onlyPending}
                onChange={(event) => { setOnlyPending(event.target.checked); }}
              />
              Only not reviewed
            </label>
          </div>
          {editable && (
            <div className="flex flex-wrap gap-2">
              <Button variant="secondary" onClick={() => { setAdding(true); }}>
                Add element
              </Button>
              {pending.length > 0 && (
                <Button variant="secondary" disabled={acceptAll.isPending} onClick={() => { acceptAll.mutate(); }}>
                  Accept remaining {pending.length}
                </Button>
              )}
            </div>
          )}
          <ul
            // Scrollable areas must be reachable by keyboard.
            tabIndex={0}
            aria-label="Elements on this screen"
            className="max-h-[50vh] divide-y divide-line overflow-auto rounded-lg border border-line bg-white"
          >
            {listed.map((element) => (
              <li key={element.id}>
                <button
                  type="button"
                  aria-pressed={element.id === selectedId}
                  className="flex w-full items-center justify-between gap-3 px-3 py-2.5 text-left text-sm hover:bg-slate-50 aria-pressed:bg-blue-50"
                  onClick={() => { select(element.id); }}
                >
                  <span className="min-w-0">
                    <span className="block truncate font-medium">{element.name}</span>
                    <span className="text-xs text-muted">{typeLabel(element.type)}</span>
                  </span>
                  <Badge tone={reviewLabels[element.reviewStatus].tone}>{reviewLabels[element.reviewStatus].label}</Badge>
                </button>
              </li>
            ))}
          </ul>
          {listed.length === 0 && <p className="text-sm text-muted">Nothing left to review here.</p>}
        </div>
      </div>
    </div>
  );
}
