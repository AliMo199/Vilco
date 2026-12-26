import { createContext, useContext } from "react";

export const NoticeContext = createContext<{ show: (message: string) => void }>({ show: () => undefined });

/** Tells the user something, such as that a control is not connected yet. */
export function useNotice() {
  return useContext(NoticeContext);
}
