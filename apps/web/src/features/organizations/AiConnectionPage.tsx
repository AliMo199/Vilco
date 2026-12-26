import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { type SubmitEvent, useState } from "react";
import { useParams } from "react-router";
import { Button, ErrorNotice, Loading, Notice, PageHeading, SelectField, TextField } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import { type AiConnection, type AiKind, hasRole } from "../../lib/types";

interface Service {
  id: string;
  label: string;
  kind: AiKind;
  baseUrl: string;
  hint: string;
}

const services: [Service, ...Service[]] = [
  {
    id: "ollama",
    label: "Ollama on this computer",
    kind: "Compatible",
    baseUrl: "http://localhost:11434/v1",
    hint: "Start Ollama first. Choose a model that can read pictures.",
  },
  {
    id: "lm-studio",
    label: "LM Studio on this computer",
    kind: "Compatible",
    baseUrl: "http://localhost:1234/v1",
    hint: "Start the local server in LM Studio first. Choose a model that can read pictures.",
  },
  {
    id: "other",
    label: "Another service with OpenAI's interface",
    kind: "Compatible",
    baseUrl: "",
    hint: "Most services and servers have one. Its address often ends with /v1.",
  },
  { id: "anthropic", label: "Anthropic", kind: "Anthropic", baseUrl: "", hint: "Needs an API key from Anthropic." },
  { id: "openai", label: "OpenAI", kind: "OpenAi", baseUrl: "", hint: "Needs an API key from OpenAI." },
];

function findService(connection: AiConnection | null): Service {
  if (connection === null) {
    return services[0];
  }
  return (
    services.find(
      (service) =>
        service.kind === connection.kind && (service.kind !== "Compatible" || service.baseUrl === connection.baseUrl),
    ) ??
    services.find((service) => service.id === "other") ??
    services[0]
  );
}

function ConnectionForm({ path, connection }: { path: string; connection: AiConnection | null }) {
  const client = useQueryClient();
  const [service, setService] = useState(() => findService(connection));
  const [baseUrl, setBaseUrl] = useState(connection?.baseUrl ?? service.baseUrl);
  const [apiKey, setApiKey] = useState("");
  const [model, setModel] = useState(connection?.model ?? "");
  const isCompatible = service.kind === "Compatible";
  const destination = { kind: service.kind, baseUrl: isCompatible ? baseUrl : null, apiKey: apiKey === "" ? null : apiKey };
  const keepsSettings = connection?.kind === service.kind && (!isCompatible || connection.baseUrl === baseUrl);
  const keepsKey = keepsSettings && connection.hasKey;

  const models = useMutation({
    mutationFn: () => api<{ models: string[]; problem: string | null }>("POST", `${path}/models`, destination),
  });
  const save = useMutation({
    mutationFn: async (numbers: Record<string, number | null>) => {
      await api("PUT", path, { ...destination, model, ...numbers });
      setApiKey("");
      return api<{ works: boolean; problem: string | null }>("POST", `${path}/test`);
    },
    onSettled: () =>
      Promise.all([
        client.invalidateQueries({ queryKey: ["ai-connection"] }),
        client.invalidateQueries({ queryKey: ["analysis-options"] }),
      ]),
  });
  const errors = save.error instanceof ApiError ? save.error.fieldErrors : {};
  const problems = models.error instanceof ApiError ? models.error.fieldErrors : {};

  function choose(id: string) {
    const next = services.find((candidate) => candidate.id === id) ?? services[0];
    setService(next);
    setBaseUrl(next.baseUrl);
    setModel("");
    setApiKey("");
    models.reset();
    save.reset();
  }

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = new FormData(event.currentTarget);
    const read = (name: string) => {
      const value = form.get(name) as string;
      return value === "" ? null : Number(value);
    };
    save.mutate({
      inputPrice: read("inputPrice"),
      outputPrice: read("outputPrice"),
      contextTokens: read("contextTokens"),
    });
  }

  return (
    <form className="max-w-xl space-y-5 rounded-lg border border-line bg-white p-5" onSubmit={submit}>
      <SelectField
        label="AI service"
        value={service.id}
        hint={service.hint}
        onChange={(event) => { choose(event.target.value); }}
      >
        {services.map((candidate) => (
          <option key={candidate.id} value={candidate.id}>
            {candidate.label}
          </option>
        ))}
      </SelectField>
      {isCompatible && (
        <TextField
          label="Address"
          type="url"
          required
          value={baseUrl}
          hint="Seen from the computer that runs Vilco. There, “localhost” is that computer itself."
          error={errors.baseUrl ?? problems.baseUrl}
          onChange={(event) => { setBaseUrl(event.target.value); }}
        />
      )}
      <TextField
        label={isCompatible ? "API key (only if the service needs one)" : "API key"}
        type="password"
        autoComplete="off"
        required={!isCompatible && !keepsKey}
        value={apiKey}
        hint={keepsKey ? "A key is stored. Leave this empty to keep it." : "Stored encrypted. Vilco never shows it again."}
        error={errors.apiKey}
        onChange={(event) => { setApiKey(event.target.value); }}
      />
      <div className="space-y-2">
        <TextField
          label="Model"
          required
          list="ai-models"
          autoComplete="off"
          value={model}
          error={errors.model}
          onChange={(event) => { setModel(event.target.value); }}
        />
        <datalist id="ai-models">
          {models.data?.models.map((name) => <option key={name} value={name} />)}
        </datalist>
        <Button variant="secondary" disabled={models.isPending} onClick={() => { models.mutate(); }}>
          {models.isPending ? "Looking…" : "Find models"}
        </Button>
        <div role="status" className="text-sm">
          {models.data !== undefined &&
            (models.data.problem ??
              (models.data.models.length === 0 ? "The service has no models yet." : "Choose one of these models:"))}
        </div>
        {models.data !== undefined && models.data.models.length > 0 && (
          <ul className="flex max-h-40 flex-wrap gap-2 overflow-auto">
            {models.data.models.map((name) => (
              <li key={name}>
                <button
                  type="button"
                  aria-pressed={model === name}
                  className="min-h-8 rounded-md border border-line px-2.5 text-sm hover:border-accent aria-pressed:border-accent aria-pressed:bg-blue-50"
                  onClick={() => { setModel(name); }}
                >
                  {name}
                </button>
              </li>
            ))}
          </ul>
        )}
        {models.isError && problems.baseUrl === undefined && <ErrorNotice error={models.error} />}
      </div>
      <details className="text-sm" open={errors.inputPrice !== undefined || errors.contextTokens !== undefined || undefined}>
        <summary className="cursor-pointer font-medium">Prices and size</summary>
        <div className="mt-3 grid gap-4 sm:grid-cols-2">
          <TextField
            label="Context in tokens"
            name="contextTokens"
            type="number"
            min={4000}
            max={2000000}
            defaultValue={connection === null || !keepsSettings ? "" : connection.contextTokens}
            hint="How much text the model can read at once. Empty: 16,000 for your own server, 200,000 for Anthropic and OpenAI. Ollama must be started with the same number."
            error={errors.contextTokens}
          />
          <TextField
            label="Dollars per million input tokens"
            name="inputPrice"
            type="number"
            min={0}
            step="any"
            defaultValue={connection === null || !keepsSettings ? "" : connection.inputPrice}
            hint="Empty: Vilco uses the list price if it knows the model, and 0 for your own server."
            error={errors.inputPrice}
          />
          <TextField
            label="Dollars per million output tokens"
            name="outputPrice"
            type="number"
            min={0}
            step="any"
            defaultValue={connection === null || !keepsSettings ? "" : connection.outputPrice}
          />
        </div>
      </details>
      <Notice tone="info">
        By saving, you allow Vilco to send screens and code of the projects in this organization to this service, when
        someone starts an analysis or a code change with it. Files that can hold passwords are never sent.
      </Notice>
      {save.isError && Object.keys(errors).length === 0 && <ErrorNotice error={save.error} />}
      {save.data?.works === true && <Notice tone="success">Saved. The model answers and can read pictures.</Notice>}
      {save.data?.works === false && <Notice tone="error">Saved, but the test failed. {save.data.problem}</Notice>}
      <Button type="submit" disabled={save.isPending}>
        {save.isPending ? "Saving and testing…" : "Save and test"}
      </Button>
      {save.isPending && isCompatible && (
        <p role="status" className="text-sm text-muted">
          A model on your own computer can need a minute or more for its first answer.
        </p>
      )}
    </form>
  );
}

export function AiConnectionPage() {
  const { organizationId = "" } = useParams();
  const client = useQueryClient();
  const organizations = useOrganizations();
  const organization = organizations.data?.find((candidate) => candidate.id === organizationId);
  const path = `/organizations/${organizationId}/ai-connection`;
  const [formNumber, setFormNumber] = useState(0);
  const state = useQuery({
    queryKey: ["ai-connection", organizationId],
    queryFn: () => api<{ connection: AiConnection | null }>("GET", path),
    refetchOnWindowFocus: false,
  });
  const remove = useMutation({
    mutationFn: () => api("DELETE", path),
    onSuccess: async () => {
      await client.invalidateQueries({ queryKey: ["ai-connection"] });
      await client.invalidateQueries({ queryKey: ["analysis-options"] });
      setFormNumber(formNumber + 1);
    },
  });
  if (state.isPending || organizations.isPending) {
    return <Loading label="Loading AI settings…" />;
  }
  if (state.isError) {
    return <ErrorNotice error={state.error} onRetry={() => void state.refetch()} />;
  }

  const { connection } = state.data;
  const canEdit = hasRole(organization?.role, "Admin");
  return (
    <div className="space-y-6">
      <PageHeading title={`AI for ${organization?.name ?? "your organization"}`} />
      <p className="max-w-2xl text-sm text-muted">
        Vilco works without AI. A model helps it to understand designs, and it is needed to change existing
        code. You choose which one. It can run on your own computer, so that nothing leaves it.
      </p>
      {!canEdit && (
        <Notice tone="info">
          {connection === null
            ? "No AI model is connected. Only an admin can connect one."
            : `${connection.model} is connected. Only an admin can change this.`}
        </Notice>
      )}
      {canEdit && <ConnectionForm key={formNumber} path={path} connection={connection} />}
      {canEdit && connection !== null && (
        <div className="space-y-3">
          {remove.isError && <ErrorNotice error={remove.error} />}
          <Button variant="danger" disabled={remove.isPending} onClick={() => { remove.mutate(); }}>
            Remove {connection.model}
          </Button>
        </div>
      )}
    </div>
  );
}
