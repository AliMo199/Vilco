# Vilco implementation status

Last updated: 2026-12-26

## Current milestone

M0 to M3 meet their exit criteria on a developer machine, with the gaps listed below. M4 has not started.

## Repository inspection

- [x] Repository inspected: it held only the engineering pack, with no code, Git history or tests.
- [x] Existing work preserved: the pack is unchanged except for a pointer to this file.
- [x] Baseline recorded: there was nothing to build or test.
- [x] Every pack document and the Blueprint schema read.

## Milestones

| Milestone | Status | Evidence |
|---|---|---|
| M0 Engineering foundation | Done locally | Clean build, lint, format and tests; compose services healthy. The CI workflow has never run, because there is no remote. |
| M1 Platform foundation | Done, with the gaps below | A signed-in user uploads designs securely; tests listed below |
| M2 Visual intelligence | Done, except Figma and live provider checks | Screenshots are analyzed, reviewed and corrected in the browser tests. Neither AI provider has been called for real. |
| M3 Requirements and Blueprint | Done | Browser tests go from screenshots to an approved, locked Blueprint. Direct SQL changes to approved versions are refused. |
| M4 Frontend generation | Not started | |
| M5 Backend/fullstack generation | Not started | |
| M6 QA and repair | Not started | |
| M7 Production hardening | Not started | |
| M8 Stack expansion | Not started | |

## Working today

- Registration, sign-in, lockout, email confirmation, password reset
- Organizations with Viewer, Member, Admin and Owner roles, and last-owner protection
- Projects: create, list, edit with conflict detection, archive, activity history
- Design uploads: content checks, limits, deduplication, re-encoding without metadata, thumbnails, deletion
- Local analysis: OCR, shapes, colors, element types, design tokens, repeated parts, likely navigation
- External analysis through Anthropic or OpenAI, with admin consent, cost records and a cost limit
- Review: correct, accept, reject or add elements; review tokens and navigation; every item shows its evidence
- Guided questions, requirements with history, and answers that survive a new analysis
- Blueprints: built from confirmed facts, editable drafts, schema and semantic checks, comparison, immutable approval
- Leased background jobs with retry, crash recovery, dependencies and cancellation
- Transactional outbox, published to RabbitMQ
- Health checks, correlation IDs, Problem Details, OpenAPI (Development only)

## Test evidence

Run on 2026-12-26 on Windows 11 with .NET SDK 11.0.101, Node.js 26.15.1 and Python 3.13.14.

| Command | Result |
|---|---|
| `dotnet build Vilco.slnx` | 0 warnings, 0 errors (warnings are errors) |
| `dotnet format Vilco.slnx --verify-no-changes` | No changes |
| `dotnet ef migrations has-pending-model-changes` | None |
| `node scripts/test-services.mjs` | 138 passed, 0 skipped (77 unit, 61 integration) on the Docker services |
| `ruff check`, `mypy` (strict), `pytest` in `services` | Clean, clean, 35 passed (16 for image decoding, OCR and rules, 19 for the AI adapters) |
| `npm audit`, `npm run lint`, `npm run build` | 0 vulnerabilities, clean, built |
| `npm test` | 11 passed |
| `npm run e2e` | 8 passed (4 flows on desktop and mobile Chromium, with axe WCAG A/AA scans) |

The AI adapters are tested against simulated responses that follow the providers' current documentation. No request
has been sent to Anthropic or OpenAI. The local analyzer has only been checked on synthetic screens and Vilco's own
pages. There is no accuracy benchmark yet.

## Known limitations

Blocking a production deployment:

- There is no production email provider, so the API refuses to start outside Development and Testing.
- There is no malware scanner. Images are re-encoded before use, but the original upload is kept in storage.
- The design processor's outbound network access is not blocked in `compose.yaml`. Production must block it.
- Data protection keys need `DataProtection:KeysDirectory` on shared, protected storage. They are not encrypted at rest.
- The API does not process forwarded headers. Behind a proxy, all users would share one sign-in rate limit.

Smaller gaps:

- Only sign-in, account and add-member requests are rate limited. Uploads are limited per project, not per user.
- Archived projects cannot be reopened, and organizations and accounts cannot be renamed or deleted.
- RabbitMQ events have no consumers yet, so the broker discards them after accepting them.
- TypeScript types are written by hand from the API contracts, so they can drift.
- Local analysis misjudges some elements. For example, it can read a dark label as a link.
- Sizes are in screenshot pixels. High-density screenshots give larger numbers for the same design.
- Spacing and shadow tokens are not extracted, and typography has sizes but no font names or weights.
- Corrections are not carried over to a new analysis.
- Figma import is not built.
- Questions come from fixed rules. They do not cover updating records, relationships between records, or roles inside
  the generated application.
- Navigation and other control actions cannot be edited in a Blueprint draft. Change the answers and rebuild.
- Rebuilding a Blueprint discards edits made in the current draft.
- Text from a deleted design file remains in existing Blueprint versions.
- Dispatched outbox messages, finished jobs and audit events are never pruned (M7).

## Decisions

See [adr](adr). Two differ from the pack:

- MinIO's public images were withdrawn in 2026, so a pinned Chainguard build is used ([0004](adr/0004-local-object-storage.md)).
- The API calls the Python services over HTTP instead of through RabbitMQ ([0006](adr/0006-design-analysis.md)).

## Needs a decision from the owner

- **AI provider key.** External analysis is approved and built, but needs a provider choice and an API key.
- **Email provider**, before any deployment.
- **Deletion and approved Blueprints**, before M7. Approved versions cannot change, but may contain text from design
  files that were deleted later.

## Next actions

1. M4: React generator that turns an approved Blueprint into files, with a manifest and deterministic templates.
2. M4: execution service that installs, builds and tests generated code in a throwaway container without network access
   or secrets. This is a release blocker, so it comes before any preview.
3. M4: capture screenshots of the built application, and export a verified ZIP.
4. With an AI key: run external analysis on real screens and check quality and cost.
