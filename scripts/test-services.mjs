// Runs the backend tests against the compose services instead of LocalDB and local stand-ins.
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import { loadEnv } from "./load-env.mjs";

const values = loadEnv();
const result = spawnSync("dotnet", ["test", "--solution", "Vilco.slnx"], {
  cwd: fileURLToPath(new URL("..", import.meta.url)),
  stdio: "inherit",
  env: {
    ...process.env,
    VILCO_TEST_SQL: values.ConnectionStrings__Vilco.replace("Database=Vilco", "Database={0}"),
    VILCO_TEST_S3_URL: values.Storage__S3__ServiceUrl,
    VILCO_TEST_S3_ACCESS_KEY: values.Storage__S3__AccessKey,
    VILCO_TEST_S3_SECRET_KEY: values.Storage__S3__SecretKey,
    VILCO_TEST_RABBITMQ_URI: values.Messaging__RabbitMqUri,
    VILCO_TEST_DESIGN_URL: values.Services__DesignProcessorUrl,
    VILCO_TEST_AI_URL: values.Services__AiOrchestratorUrl,
    VILCO_TEST_SERVICE_KEY: values.Services__Key,
  },
});
process.exitCode = result.status ?? 1;
