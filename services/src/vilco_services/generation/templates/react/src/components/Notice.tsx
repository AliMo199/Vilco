import { type ReactNode, useCallback, useMemo, useState } from "react";
import { NoticeContext } from "./notice-context";

export function NoticeProvider({ children }: { children: ReactNode }) {
  const [message, setMessage] = useState<string | null>(null);
  const show = useCallback((text: string) => {
    setMessage(text);
  }, []);
  const value = useMemo(() => ({ show }), [show]);
  return (
    <NoticeContext value={value}>
      {children}
      <div role="status" className="fixed inset-x-4 bottom-4 z-50 mx-auto max-w-md">
        {message !== null && (
          <div className="flex items-start justify-between gap-4 rounded-md bg-slate-900 p-4 text-sm text-white shadow-lg">
            <p>{message}</p>
            <button
              type="button"
              className="font-medium underline"
              onClick={() => {
                setMessage(null);
              }}
            >
              Close
            </button>
          </div>
        )}
      </div>
    </NoticeContext>
  );
}
