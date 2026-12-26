import { Link, Route, Routes } from "react-router";
import { NoticeProvider } from "../components/Notice";
import { screens } from "./screens";

function NotFound() {
  return (
    <main className="p-8">
      <h1 className="text-xl font-semibold">Page not found</h1>
      <Link className="mt-4 inline-block text-accent underline" to="/">
        Go to the start page
      </Link>
    </main>
  );
}

export function App() {
  return (
    <NoticeProvider>
      <Routes>
        {screens.map(({ path, Page }) => (
          <Route key={path} path={path} element={<Page />} />
        ))}
        <Route path="*" element={<NotFound />} />
      </Routes>
    </NoticeProvider>
  );
}
