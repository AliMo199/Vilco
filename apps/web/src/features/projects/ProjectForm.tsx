import { useMutation, useQueryClient } from "@tanstack/react-query";
import { type ReactNode, type SubmitEvent, useState } from "react";
import { useNavigate } from "react-router";
import { Button, ErrorNotice, Loading, PageHeading, SelectField, TextArea, TextField } from "../../components/ui";
import { api, ApiError } from "../../lib/api";
import { useOrganizations } from "../../lib/session";
import { hasRole, type Project, type ProjectKind } from "../../lib/types";
import { scopeLabels } from "./labels";

interface ProjectFormProps {
  project?: Project;
  submitLabel: string;
  children?: ReactNode;
  save: (values: Record<string, FormDataEntryValue>) => Promise<Project>;
  onSaved: (project: Project) => void;
}

export function ProjectForm({ project, submitLabel, children, save, onSaved }: ProjectFormProps) {
  const client = useQueryClient();
  const [kind, setKind] = useState<ProjectKind>(project?.kind ?? "Design");
  const mutation = useMutation({
    mutationFn: save,
    onSuccess: async (saved) => {
      client.setQueryData(["project", saved.id], saved);
      await client.invalidateQueries({ queryKey: ["projects"] });
      onSaved(saved);
    },
  });
  const errors: Record<string, string | undefined> =
    mutation.error instanceof ApiError ? mutation.error.fieldErrors : {};

  function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    mutation.mutate({
      generationScope: project?.generationScope ?? "Fullstack",
      ...Object.fromEntries(new FormData(event.currentTarget)),
    });
  }

  return (
    <form className="max-w-xl space-y-5" onSubmit={submit}>
      {mutation.isError && Object.keys(errors).length === 0 && <ErrorNotice error={mutation.error} />}
      <TextField label="Name" name="name" required maxLength={120} defaultValue={project?.name} error={errors.name} />
      <TextArea
        label="Description (optional)"
        name="description"
        maxLength={2000}
        defaultValue={project?.description}
        error={errors.description}
      />
      {project === undefined && (
        <SelectField
          label="What do you start from?"
          name="kind"
          value={kind}
          onChange={(event) => { setKind(event.target.value as ProjectKind); }}
        >
          <option value="Design">Pictures of screens, to build a new application</option>
          <option value="Code">Existing code, to change it</option>
        </SelectField>
      )}
      {kind === "Design" && <SelectField
        label="What should Vilco generate?"
        name="generationScope"
        defaultValue={project?.generationScope ?? "Fullstack"}
        error={errors.generationScope}
      >
        {Object.entries(scopeLabels).map(([value, label]) => (
          <option key={value} value={value}>
            {label}
          </option>
        ))}
      </SelectField>}
      {children}
      <Button type="submit" disabled={mutation.isPending}>
        {mutation.isPending ? "Saving…" : submitLabel}
      </Button>
    </form>
  );
}

export function NewProjectPage() {
  const navigate = useNavigate();
  const organizations = useOrganizations();
  if (organizations.isPending) {
    return <Loading label="Loading…" />;
  }
  if (organizations.isError) {
    return <ErrorNotice error={organizations.error} onRetry={() => void organizations.refetch()} />;
  }

  const available = organizations.data.filter((organization) => hasRole(organization.role, "Member"));
  return (
    <div className="space-y-6">
      <PageHeading title="New project" />
      <ProjectForm
        submitLabel="Create project"
        save={(values) => api<Project>("POST", "/projects", values)}
        onSaved={(project) => void navigate(`/projects/${project.id}`)}
      >
        <SelectField label="Organization" name="organizationId">
          {available.map((organization) => (
            <option key={organization.id} value={organization.id}>
              {organization.name}
            </option>
          ))}
        </SelectField>
      </ProjectForm>
    </div>
  );
}
