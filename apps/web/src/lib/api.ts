interface Problem {
  detail?: string;
  code?: string;
  correlationId?: string;
  errors?: Record<string, string[]>;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code: string;
  readonly correlationId: string | undefined;
  readonly fieldErrors: Record<string, string>;

  constructor(status: number, problem: Problem) {
    super(problem.detail ?? fallbackMessage(status));
    this.name = "ApiError";
    this.status = status;
    this.code = problem.code ?? "unknown";
    this.correlationId = problem.correlationId;
    this.fieldErrors = Object.fromEntries(
      Object.entries(problem.errors ?? {}).map(([field, messages]) => [field, messages[0] ?? "Invalid value."]),
    );
  }
}

function fallbackMessage(status: number): string {
  if (status === 429) {
    return "Too many attempts. Wait a minute and try again.";
  }
  return status === 0 ? "Vilco could not be reached. Check your connection." : "Something went wrong.";
}

async function readProblem(response: Response): Promise<Problem> {
  try {
    return (await response.json()) as Problem;
  } catch {
    return {};
  }
}

/** Calls the platform API. The caller names the response type from the API contract. */
export async function api<T>(method: string, path: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { "X-Vilco-Client": "web" };
  const init: RequestInit = { method, headers, credentials: "same-origin" };
  if (body instanceof FormData) {
    init.body = body;
  } else if (body !== undefined) {
    headers["Content-Type"] = "application/json";
    init.body = JSON.stringify(body);
  }

  let response: Response;
  try {
    response = await fetch(`/api/v1${path}`, init);
  } catch {
    throw new ApiError(0, {});
  }

  if (!response.ok) {
    throw new ApiError(response.status, await readProblem(response));
  }

  const text = await response.text();
  return (text.length > 0 ? JSON.parse(text) : undefined) as T;
}

export function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : "Something went wrong.";
}
