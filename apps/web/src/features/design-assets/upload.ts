import { api, errorMessage } from "../../lib/api";
import type { DesignAsset } from "../../lib/types";

export const acceptedTypes = ["image/png", "image/jpeg", "image/webp"];
const maxFileBytes = 20 * 1024 * 1024;
const parallelUploads = 3;

export interface UploadOutcome {
  fileName: string;
  error: string | null;
}

/** Fast feedback only. The API checks the actual content. */
export function findObviousProblem(file: File): string | null {
  if (!acceptedTypes.includes(file.type)) {
    return "Use a PNG, JPEG or WebP image.";
  }
  return file.size > maxFileBytes ? "Files can be at most 20 MB." : null;
}

async function uploadOne(projectId: string, file: File): Promise<UploadOutcome> {
  const problem = findObviousProblem(file);
  if (problem !== null) {
    return { fileName: file.name, error: problem };
  }

  const form = new FormData();
  form.append("file", file);
  try {
    await api<DesignAsset>("POST", `/projects/${projectId}/design-assets`, form);
    return { fileName: file.name, error: null };
  } catch (error) {
    return { fileName: file.name, error: errorMessage(error) };
  }
}

/** Uploads a few files at a time. One failure does not stop the others. */
export async function uploadAll(
  projectId: string,
  files: File[],
  onProgress: (finished: number) => void,
): Promise<UploadOutcome[]> {
  const outcomes: UploadOutcome[] = [];
  const queue = files.entries();
  let finished = 0;

  async function work() {
    for (const [index, file] of queue) {
      outcomes[index] = await uploadOne(projectId, file);
      finished += 1;
      onProgress(finished);
    }
  }

  await Promise.all(Array.from({ length: parallelUploads }, work));
  return outcomes;
}
