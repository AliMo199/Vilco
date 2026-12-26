import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

export default defineConfig({
  plugins: [react(), tailwindcss()],
  // The backend must appear to be on the same address, so that its sign-in cookie works.
  server: { proxy: { "/api": process.env.API_URL ?? "http://localhost:5080" } },
  test: { environment: "jsdom", include: ["src/**/*.test.{ts,tsx}"] },
});
