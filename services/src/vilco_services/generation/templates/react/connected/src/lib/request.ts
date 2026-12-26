import { apiUrl } from "./config";

export class ApiError extends Error {
  readonly status: number;
  readonly fieldErrors: Record<string, string>;

  constructor(status: number, message: string, fieldErrors: Record<string, string>) {
    super(message);
    this.name = "ApiError";
    this.status = status;
    this.fieldErrors = fieldErrors;
  }
}

interface Problem {
  detail?: string;
  errors?: Record<string, string[]>;
}

export async function request(method: string, path: string, body?: unknown): Promise<unknown> {
  const response = await fetch(`${apiUrl}${path}`, {
    method,
    credentials: "same-origin",
    // The backend refuses changes without this header, which other websites cannot send.
    headers: { "Content-Type": "application/json", "X-App-Client": "web" },
    ...(body === undefined ? {} : { body: JSON.stringify(body) }),
  });
  const text = await response.text();
  if (response.ok) {
    return text === "" ? undefined : JSON.parse(text);
  }
  let problem: Problem = {};
  try {
    problem = JSON.parse(text) as Problem;
  } catch {
    // Not every failure has a JSON body.
  }
  const fieldErrors = Object.entries(problem.errors ?? {}).map(([field, messages]) => [field, messages[0] ?? "Not valid."]);
  const message = response.status === 401 ? "Sign in to continue." : (problem.detail ?? "Something went wrong. Try again.");
  throw new ApiError(response.status, message, Object.fromEntries(fieldErrors) as Record<string, string>);
}
