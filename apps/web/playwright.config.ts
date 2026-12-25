import { defineConfig, devices } from "@playwright/test";
import { fileURLToPath } from "node:url";

const apiUrl = "http://localhost:5081";
const webUrl = "http://localhost:5174";
const root = fileURLToPath(new URL("../..", import.meta.url));

export const mailDirectory = `${root}.local/e2e/mail`;

// Runs beside a normal development session: separate ports, database, objects and mail.
export default defineConfig({
  testDir: "e2e",
  forbidOnly: Boolean(process.env.CI),
  reporter: process.env.CI ? [["github"], ["html", { open: "never" }]] : "list",
  use: { baseURL: webUrl, trace: "retain-on-failure" },
  projects: [
    { name: "desktop", use: { ...devices["Desktop Chrome"] } },
    { name: "mobile", use: { ...devices["Pixel 7"] } },
  ],
  webServer: [
    {
      command: "dotnet run --project src/platform/Vilco.Api --no-launch-profile",
      cwd: root,
      url: `${apiUrl}/health/ready`,
      timeout: 180_000,
      env: {
        ASPNETCORE_ENVIRONMENT: "Development",
        ASPNETCORE_URLS: apiUrl,
        ConnectionStrings__Vilco:
          process.env.VILCO_E2E_SQL ??
          "Server=(localdb)\\MSSQLLocalDB;Database=VilcoE2E;Integrated Security=true;TrustServerCertificate=true",
        App__PublicUrl: webUrl,
        Storage__LocalDirectory: `${root}.local/e2e/objects`,
        Email__PickupDirectory: mailDirectory,
        RateLimits__AuthPerMinute: "1000",
      },
    },
    {
      command: "node node_modules/vite/bin/vite.js --port 5174",
      url: webUrl,
      env: { VILCO_API_URL: apiUrl },
    },
  ],
});
