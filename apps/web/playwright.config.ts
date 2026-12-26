import { defineConfig, devices } from "@playwright/test";
import { fileURLToPath } from "node:url";

const apiUrl = "http://localhost:5081";
const webUrl = "http://localhost:5174";
const root = fileURLToPath(new URL("../..", import.meta.url));
const python = `${root}services/.venv/${process.platform === "win32" ? "Scripts/python.exe" : "bin/python"}`;
const serviceKey = "end-to-end-tests";
const servicePorts = [5093, 5094, 5097, 5098] as const;

export const aiPort = 5099;
export const mailDirectory = `${root}.local/e2e/mail`;

// Runs beside a normal development session: separate ports, database, objects and mail.
export default defineConfig({
  testDir: "e2e",
  forbidOnly: Boolean(process.env.CI),
  reporter: process.env.CI ? [["github"], ["html", { open: "never" }]] : "list",
  use: { baseURL: webUrl, trace: "retain-on-failure", contextOptions: { reducedMotion: "reduce" } },
  projects: [
    { name: "desktop", use: { ...devices["Desktop Chrome"] } },
    { name: "mobile", use: { ...devices["Pixel 7"] } },
  ],
  webServer: [
    ...(["design", "ai", "generation", "execution"] as const).map((name, index) => ({
      command: `"${python}" -m uvicorn --factory vilco_services.${name}.app:create --port ${servicePorts[index]}`,
      cwd: `${root}services`,
      url: `http://127.0.0.1:${servicePorts[index]}/health`,
      timeout: 60_000,
      env: { VILCO_SERVICE_KEY: serviceKey, VILCO_AI_ALLOW_PRIVATE: "true" },
    })),
    // The only AI in these tests. No image leaves this computer.
    { command: `node e2e/fake-ai-server.ts ${aiPort}`, url: `http://127.0.0.1:${aiPort}/v1/models` },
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
        Services__Key: serviceKey,
        Services__DesignProcessorUrl: `http://127.0.0.1:${servicePorts[0]}`,
        Services__AiOrchestratorUrl: `http://127.0.0.1:${servicePorts[1]}`,
        Services__GenerationUrl: `http://127.0.0.1:${servicePorts[2]}`,
        Services__ExecutionUrl: `http://127.0.0.1:${servicePorts[3]}`,
      },
    },
    {
      command: "node node_modules/vite/bin/vite.js --port 5174",
      url: webUrl,
      env: { VILCO_API_URL: apiUrl },
    },
  ],
});
