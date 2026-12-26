# Vilco implementation status

Last updated: 2026-12-26

## Current milestone

M0 to M5 meet their exit criteria on a developer machine, with the gaps listed below. M6 has not started.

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
| M4 Frontend generation | Done | Browser tests go from screenshots to a downloaded ZIP. The ZIP also installs, tests and builds in a clean container without Vilco. |
| M5 Backend/fullstack generation | Done | A generated application registers people and saves records in SQL Server inside the sandbox. A downloaded backend also passes its tests in Microsoft's own containers. |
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
- React applications generated from approved Blueprints, with tokens, routes, forms, lists and tests
- ASP.NET Core and SQL Server backends with access rules, accounts, validation, migrations, OpenAPI and tests
- Designed forms and sign-in screens connected to the generated backend
- Sealed builds: types, lint, tests, production build, page errors, accessibility, and a picture of every page
- Full-stack builds against a real, empty SQL Server, including using the forms in a browser
- Quality report with everything that was not checked, and a verified ZIP download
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
| `node scripts/test-services.mjs` | 171 passed, 0 skipped (97 unit, 74 integration) on the Docker services |
| `ruff check`, `mypy` (strict), `pytest` in `services` | Clean, clean, 80 passed (16 for images and OCR, 19 for the AI adapters, 32 for generation, 13 for the sandboxes) |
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
- The sandbox shares the host's kernel. Unknown users need a stronger runtime on a separate host first ([0008](adr/0008-generation-and-sandbox.md)).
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
- Generated applications have no search, no editing of records in the user interface, no links between records and no
  roles. Pictures, charts and icons are placeholders.
- Generated accounts have no email confirmation or password recovery.
- Full-stack builds need about 5 GB of memory, so only one runs at a time.
- Generated layouts adapt to the window, but only one screen size was in the design. Phone layouts are a guess.
- Generated pages are not compared with the design automatically (M6). Users see both side by side.
- Generated packages are not scanned for known vulnerabilities, because the sandbox has no network.
- Cancelling does not stop a build that is already in the sandbox. Its result is discarded, within ten minutes.
- Blueprints approved before M4 have no measured colors or field connections, and those approved before M5 have no
  connected sign-in screens. Rebuild and approve them again first.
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

1. M6: compare each generated page with its design and report differences by kind.
2. M6: bounded repairs, at most two per problem, that never weaken tests.
3. M6: scan generated packages for known vulnerabilities outside the sandbox.
4. With an AI key: run external analysis on real screens and check quality and cost.
