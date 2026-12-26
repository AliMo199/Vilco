import type { ReactNode } from "react";
import { useNotice } from "./notice-context";

/** A form whose purpose is known but not connected to anything. It explains that instead of pretending. */
export function PlainForm({ message, className, children }: { message: string; className?: string; children: ReactNode }) {
  const notice = useNotice();
  return (
    <form
      className={className}
      onSubmit={(event) => {
        event.preventDefault();
        notice.show(message);
      }}
    >
      {children}
    </form>
  );
}
