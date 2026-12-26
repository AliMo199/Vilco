import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { type DragEvent, useId, useState } from "react";
import { Badge, Button, ErrorNotice, Loading, Notice } from "../../components/ui";
import { api } from "../../lib/api";
import type { AssetProcessingStatus, ContentLink, DesignAsset, Page } from "../../lib/types";
import { acceptedTypes, uploadAll } from "./upload";

const statusBadges: Record<AssetProcessingStatus, { label: string; tone: "active" | "good" | "bad" | "neutral" }> = {
  Pending: { label: "Checking", tone: "active" },
  Ready: { label: "Ready", tone: "good" },
  Failed: { label: "Check failed: upload again", tone: "bad" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
};

function Preview({ asset }: { asset: DesignAsset }) {
  const link = useQuery({
    queryKey: ["content-link", asset.id],
    queryFn: () => api<ContentLink>("POST", `/projects/${asset.projectId}/design-assets/${asset.id}/content-link`),
    enabled: asset.processingStatus === "Ready",
    // Links last five minutes.
    staleTime: 4 * 60_000,
    refetchInterval: 4 * 60_000,
  });
  return (
    <div className="flex h-44 items-center justify-center overflow-hidden rounded-t-lg border-b border-line bg-slate-100">
      {link.data === undefined ? (
        <span className="text-sm text-muted">{link.isError ? "Preview unavailable" : "Preparing preview…"}</span>
      ) : (
        <img
          src={link.data.url}
          alt={`Preview of ${asset.fileName}`}
          loading="lazy"
          className="size-full object-contain object-top"
        />
      )}
    </div>
  );
}

function AssetCard({ asset, canEdit }: { asset: DesignAsset; canEdit: boolean }) {
  const client = useQueryClient();
  const remove = useMutation({
    mutationFn: () => api("DELETE", `/projects/${asset.projectId}/design-assets/${asset.id}`),
    onSuccess: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: ["assets", asset.projectId] }),
        client.invalidateQueries({ queryKey: ["activity", asset.projectId] }),
      ]),
  });
  const [confirming, setConfirming] = useState(false);
  const status = statusBadges[asset.processingStatus];
  return (
    <li className="rounded-lg border border-line bg-white">
      <Preview asset={asset} />
      <div className="space-y-3 p-4">
        <div>
          <h3 className="truncate text-sm font-medium" title={asset.fileName}>
            {asset.fileName}
          </h3>
          <p className="text-xs text-muted">
            {asset.width} × {asset.height} px · {(asset.fileSizeBytes / 1024).toFixed(0)} KB
          </p>
        </div>
        <Badge tone={status.tone}>{status.label}</Badge>
        {remove.isError && <ErrorNotice error={remove.error} />}
        {confirming && (
          <p className="text-sm">
            The file and its analysis are removed. Blueprints and applications made from it keep their text until you delete
            the project.
          </p>
        )}
        {canEdit && (
          <div className="flex flex-wrap gap-2">
            <Button
              variant="danger"
              disabled={remove.isPending}
              aria-label={confirming ? `Confirm deleting ${asset.fileName}` : `Delete ${asset.fileName}`}
              onClick={() => {
                if (confirming) {
                  remove.mutate();
                } else {
                  setConfirming(true);
                }
              }}
            >
              {confirming ? "Delete for good" : "Delete"}
            </Button>
            {confirming && (
              <Button variant="secondary" onClick={() => { setConfirming(false); }}>
                Keep
              </Button>
            )}
          </div>
        )}
      </div>
    </li>
  );
}

function Uploader({ projectId }: { projectId: string }) {
  const inputId = useId();
  const client = useQueryClient();
  const [dragging, setDragging] = useState(false);
  const [progress, setProgress] = useState({ finished: 0, total: 0 });
  const upload = useMutation({
    mutationFn: (files: File[]) => {
      setProgress({ finished: 0, total: files.length });
      return uploadAll(projectId, files, (finished) => {
        setProgress({ finished, total: files.length });
      });
    },
    onSuccess: () =>
      Promise.all(
        ["assets", "activity", "project"].map((key) => client.invalidateQueries({ queryKey: [key, projectId] })),
      ),
  });
  const failures = upload.data?.filter((outcome) => outcome.error !== null) ?? [];
  const succeeded = (upload.data?.length ?? 0) - failures.length;

  function start(files: FileList | null) {
    if (files !== null && files.length > 0 && !upload.isPending) {
      upload.mutate([...files]);
    }
  }

  function drop(event: DragEvent) {
    event.preventDefault();
    setDragging(false);
    start(event.dataTransfer.files);
  }

  return (
    <div className="space-y-3">
      <div
        className={`rounded-lg border border-dashed px-6 py-8 text-center ${dragging ? "border-accent bg-blue-50" : "border-slate-400 bg-white"}`}
        onDragOver={(event) => {
          event.preventDefault();
          setDragging(true);
        }}
        onDragLeave={() => { setDragging(false); }}
        onDrop={drop}
      >
        <label htmlFor={inputId} className="block text-sm font-medium">
          Add screenshots or design images
        </label>
        <p id={`${inputId}-hint`} className="mt-1 text-sm text-muted">
          Drop files here or choose them. PNG, JPEG or WebP, up to 20 MB each.
        </p>
        <input
          id={inputId}
          type="file"
          multiple
          accept={acceptedTypes.join(",")}
          aria-describedby={`${inputId}-hint`}
          disabled={upload.isPending}
          className="mx-auto mt-4 block max-w-full text-sm file:mr-3 file:min-h-10 file:cursor-pointer file:rounded-md file:border-0 file:bg-accent file:px-4 file:font-medium file:text-white"
          onChange={(event) => {
            start(event.target.files);
            event.target.value = "";
          }}
        />
      </div>
      {upload.isPending && (
        <Notice tone="info">
          Uploading: {progress.finished} of {progress.total} done
        </Notice>
      )}
      {succeeded > 0 && (
        <Notice tone="success">
          {succeeded} {succeeded === 1 ? "file" : "files"} uploaded.
        </Notice>
      )}
      {failures.length > 0 && (
        <Notice tone="error">
          <ul className="space-y-1">
            {failures.map((failure, index) => (
              <li key={index}>
                <strong className="font-medium">{failure.fileName}:</strong> {failure.error}
              </li>
            ))}
          </ul>
        </Notice>
      )}
    </div>
  );
}

export function DesignLibrary({ projectId, canEdit }: { projectId: string; canEdit: boolean }) {
  const assets = useQuery({
    queryKey: ["assets", projectId],
    queryFn: () => api<Page<DesignAsset>>("GET", `/projects/${projectId}/design-assets?pageSize=100`),
    refetchInterval: (query) =>
      query.state.data?.items.some((asset) => asset.processingStatus === "Pending") ? 1500 : false,
  });
  return (
    <section aria-labelledby="designs-heading" className="space-y-4">
      <h2 id="designs-heading" className="text-lg font-semibold">
        Design files
      </h2>
      {canEdit && <Uploader projectId={projectId} />}
      {assets.isPending && <Loading label="Loading design files…" />}
      {assets.isError && <ErrorNotice error={assets.error} onRetry={() => void assets.refetch()} />}
      {assets.data?.totalCount === 0 && <p className="text-sm text-muted">No design files yet.</p>}
      <ul className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {assets.data?.items.map((asset) => <AssetCard key={asset.id} asset={asset} canEdit={canEdit} />)}
      </ul>
    </section>
  );
}
