import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { type SubmitEvent, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { Badge, Button, ErrorNotice, Loading, Notice, PageHeading, SelectField, TextArea, TextField } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import type { BlueprintDetail, Question, Requirement } from "../../lib/types";
import { useProject } from "../projects/useProject";

const statusBadges = {
  Open: { label: "Open", tone: "neutral" },
  Answered: { label: "Answered", tone: "good" },
  Undecided: { label: "Undecided", tone: "active" },
} as const;

function QuestionCard({ question, url, editable }: { question: Question; url: string; editable: boolean }) {
  const client = useQueryClient();
  const [value, setValue] = useState(question.answerValue);
  const save = useMutation({
    mutationFn: (answer: { value: string | null; text?: string }) =>
      api<Question>("PUT", `${url}/questions/${question.id}/answer`, { ...answer, rowVersion: question.rowVersion }),
    onSuccess: async (saved) => {
      client.setQueriesData<Question[]>({ queryKey: ["questions"] }, (all) =>
        all?.map((item) => (item.id === saved.id ? saved : item)),
      );
      await client.invalidateQueries({ queryKey: ["requirements"] });
    },
  });
  const textLabel = question.options.find((option) => option.value === value)?.textLabel ?? null;
  const badge = statusBadges[question.status];

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    const text = new FormData(event.currentTarget).get("text");
    save.mutate({ value, ...(typeof text === "string" ? { text } : {}) });
  }

  return (
    <li className="rounded-lg border border-line bg-white p-5">
      <form className="space-y-4" onSubmit={submit}>
        <fieldset className="space-y-3" disabled={!editable || save.isPending}>
          <legend className="font-medium">{question.prompt}</legend>
          <p className="flex flex-wrap items-center gap-2 text-sm text-muted">
            <Badge tone={badge.tone}>{badge.label}</Badge>
            {question.reason}
          </p>
          {question.options.map((option) => (
            <label key={option.value} className="flex items-start gap-3 text-sm">
              <input
                type="radio"
                name={`answer-${question.id}`}
                className="mt-0.5 size-4"
                checked={value === option.value}
                onChange={() => { setValue(option.value); }}
              />
              {option.label}
            </label>
          ))}
          {textLabel !== null && (
            <TextField label={textLabel} name="text" required maxLength={200} defaultValue={question.answerText ?? ""} />
          )}
        </fieldset>
        {save.isError && <ErrorNotice error={save.error} />}
        {editable && (
          <div className="flex flex-wrap gap-2">
            <Button type="submit" disabled={value === null || save.isPending}>
              Save answer
            </Button>
            <Button
              variant="secondary"
              disabled={save.isPending}
              onClick={() => {
                setValue(null);
                save.mutate({ value: null });
              }}
            >
              Leave undecided
            </Button>
          </div>
        )}
      </form>
    </li>
  );
}

const typeLabels = {
  Functional: "Something it does",
  NonFunctional: "A quality, such as speed",
  Constraint: "A rule it must follow",
  Assumption: "An assumption",
};

function Requirements({ url, projectId, editable }: { url: string; projectId: string; editable: boolean }) {
  const client = useQueryClient();
  const requirements = useQuery({
    queryKey: ["requirements", projectId],
    queryFn: () => api<Requirement[]>("GET", `${url}/requirements`),
  });
  const refresh = () => client.invalidateQueries({ queryKey: ["requirements", projectId] });
  const add = useMutation({
    mutationFn: (values: object) => api("POST", `${url}/requirements`, { ...values, reviewStatus: "Accepted" }),
    onSuccess: refresh,
  });
  const reject = useMutation({
    mutationFn: (requirement: Requirement) =>
      api("PUT", `${url}/requirements/${requirement.id}`, { ...requirement, reviewStatus: "Rejected" }),
    onSuccess: refresh,
  });
  const visible = requirements.data?.filter((requirement) => requirement.reviewStatus !== "Rejected") ?? [];
  const errors: Record<string, string | undefined> = add.error instanceof ApiError ? add.error.fieldErrors : {};

  return (
    <section aria-labelledby="requirements-heading" className="space-y-4">
      <h2 id="requirements-heading" className="text-lg font-semibold">
        Requirements
      </h2>
      {requirements.isError && <ErrorNotice error={requirements.error} onRetry={() => void requirements.refetch()} />}
      {requirements.isSuccess && visible.length === 0 && (
        <p className="text-sm text-muted">Your answers appear here as requirements. You can add your own too.</p>
      )}
      {visible.length > 0 && (
        <ul className="divide-y divide-line rounded-lg border border-line bg-white">
          {visible.map((requirement) => (
            <li key={requirement.id} className="flex flex-wrap items-center justify-between gap-3 p-4 text-sm">
              <div className="min-w-0">
                <p className="break-words">
                  <span className="mr-2 text-muted">{requirement.key}</span>
                  {requirement.title}
                </p>
                {requirement.description !== "" && <p className="mt-1 text-muted">{requirement.description}</p>}
              </div>
              {editable && !requirement.isFromQuestion && (
                <Button
                  variant="danger"
                  disabled={reject.isPending}
                  aria-label={`Remove ${requirement.key}`}
                  onClick={() => { reject.mutate(requirement); }}
                >
                  Remove
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {reject.isError && <ErrorNotice error={reject.error} />}
      {editable && (
        <form
          className="max-w-xl space-y-4"
          onSubmit={(event) => {
            event.preventDefault();
            const form = event.currentTarget;
            add.mutate(Object.fromEntries(new FormData(form)), { onSuccess: () => { form.reset(); } });
          }}
        >
          <h3 className="font-semibold">Add a requirement</h3>
          {add.isError && Object.keys(errors).length === 0 && <ErrorNotice error={add.error} />}
          <TextField label="What must be true?" name="title" required maxLength={300} error={errors.title} />
          <TextArea label="Details (optional)" name="description" maxLength={2000} error={errors.description} />
          <div className="grid gap-4 sm:grid-cols-2">
            <SelectField label="Kind" name="type">
              {Object.entries(typeLabels).map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </SelectField>
            <SelectField label="Priority" name="priority" defaultValue="Medium">
              {["Critical", "High", "Medium", "Low"].map((priority) => (
                <option key={priority}>{priority}</option>
              ))}
            </SelectField>
          </div>
          <Button type="submit" variant="secondary" disabled={add.isPending}>
            Add requirement
          </Button>
        </form>
      )}
    </section>
  );
}

export function QuestionsPage() {
  const { projectId = "" } = useParams();
  const navigate = useNavigate();
  const client = useQueryClient();
  const url = `/projects/${projectId}`;
  const { project, error, canEdit, isLoading } = useProject(projectId);
  const questions = useQuery({
    queryKey: ["questions", projectId, canEdit],
    // Refreshing repeats safely: it matches the questions to the latest review and keeps valid answers.
    queryFn: () =>
      canEdit ? api<Question[]>("POST", `${url}/questions/refresh`) : api<Question[]>("GET", `${url}/questions`),
    enabled: !isLoading && error === null,
    staleTime: Infinity,
    gcTime: 0,
  });
  const build = useMutation({
    mutationFn: () => api<BlueprintDetail>("POST", `${url}/blueprints`),
    onSuccess: async (created) => {
      client.setQueryData(["blueprint", created.version.id], created);
      await Promise.all(
        ["project", "blueprints", "activity"].map((key) => client.invalidateQueries({ queryKey: [key, projectId] })),
      );
      await navigate(`/projects/${projectId}/blueprints/${created.version.id}`);
    },
  });

  if (error !== null) {
    return <ErrorNotice error={error} />;
  }
  if (project === undefined || questions.isPending) {
    return <Loading label="Preparing questions…" />;
  }

  const open = questions.data?.filter((question) => question.status === "Open").length ?? 0;
  return (
    <div className="space-y-8">
      <div className="space-y-2">
        <Link className="text-sm font-medium text-accent underline underline-offset-2" to={url}>
          {project.name}
        </Link>
        <PageHeading title="Questions about behavior" />
        <p className="max-w-2xl text-sm text-muted">
          Pictures show how an application looks, not what it does. Your answers decide what gets built. If you are not
          sure, leave a question undecided and Vilco will mark that part as unfinished.
        </p>
      </div>
      {questions.isError && <ErrorNotice error={questions.error} onRetry={() => void questions.refetch()} />}
      {questions.data !== undefined && (
        <section aria-labelledby="questions-heading" className="space-y-4">
          <h2 id="questions-heading" className="text-lg font-semibold">
            {open === 0 ? "All questions are settled" : `${open} of ${questions.data.length} questions open`}
          </h2>
          <ul className="space-y-4">
            {questions.data.map((question) => (
              <QuestionCard key={`${question.id}-${question.rowVersion}`} question={question} url={url} editable={canEdit} />
            ))}
          </ul>
        </section>
      )}
      <Requirements url={url} projectId={projectId} editable={canEdit} />
      {canEdit && questions.isSuccess && (
        <section aria-labelledby="build-heading" className="space-y-3">
          <h2 id="build-heading" className="text-lg font-semibold">
            Next: the blueprint
          </h2>
          <Notice tone="info">
            Building creates a new draft from your review and answers. It replaces the current draft, including edits you
            made there. Approved versions stay.
          </Notice>
          {build.isError && <ErrorNotice error={build.error} />}
          <Button disabled={build.isPending} onClick={() => { build.mutate(); }}>
            {build.isPending ? "Building…" : "Build blueprint"}
          </Button>
        </section>
      )}
    </div>
  );
}
