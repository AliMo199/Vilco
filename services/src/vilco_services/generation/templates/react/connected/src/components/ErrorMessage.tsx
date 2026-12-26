import { Link } from "react-router";
import { signInPath } from "../lib/config";
import { ApiError } from "../lib/request";

export function ErrorMessage({ error, labels = {} }: { error: unknown; labels?: Record<string, string> }) {
  const message = error instanceof Error ? error.message : "Something went wrong.";
  const fields = error instanceof ApiError ? Object.entries(error.fieldErrors) : [];
  return (
    <div role="alert" className="mt-3 rounded-control border border-red-300 bg-red-50 p-3 text-sm text-red-900">
      <p>{message}</p>
      {fields.length > 0 && (
        <ul className="mt-1 list-disc pl-5">
          {fields.map(([field, text]) => (
            <li key={field}>
              {labels[field] ?? field}: {text}
            </li>
          ))}
        </ul>
      )}
      {error instanceof ApiError && error.status === 401 && signInPath !== null && (
        <Link to={signInPath} className="font-medium underline">
          Go to sign in
        </Link>
      )}
    </div>
  );
}
