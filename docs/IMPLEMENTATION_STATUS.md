# Vilco implementation status

Last updated: 2026-12-26

## Current milestone

M0 to M7 meet their exit criteria on a developer machine, with the gaps listed below. M8 has not started. Vilco has not
been deployed to a real server yet.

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
| M6 QA and repair | Done, for layout repairs | Browser tests build two applications, compare them with their designs and repair them. Similarity rose from 47% to 65% on a phone layout and from 61% to 64% on a desktop layout. Failing builds or tests are not repaired. |
| M7 Production hardening | Done locally | The production containers start and pass 17 checks from outside. A destroyed system was restored from a backup with identical files. 50 people at once see 95% of reads in under 50 ms. |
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
- Comparison of every generated page with its design: similarity, differences by kind, and a picture that marks them
- Repairs of vertical spacing on request, at most two, with every check repeated and the version before kept
- Lookup of known security problems in all generated packages
- Quality report with everything that was not checked, and a verified ZIP download
- Usage and limits for each organization, and rate limits for each person and address
- Deletion of projects, organizations and accounts, with all files and rows
- Expiry of old technical records
- Mail through any SMTP provider
- Production containers, backups with a tested restore, metrics and traces ([operations.md](operations.md))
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
| `node scripts/test-services.mjs` | 207 passed, 0 skipped (103 unit, 104 integration) on the Docker services, three times in a row |
| `ruff check`, `mypy` (strict), `pytest` in `services` | Clean, clean, 95 passed (18 for images and OCR, 11 for comparing pages, 19 for the AI adapters, 34 for generation, 13 for the sandboxes) |
| `npm audit`, `npm run lint`, `npm run build` | 0 vulnerabilities, clean, built |
| `npm test` | 15 passed |
| `npm run e2e` | 10 passed (5 flows on desktop and mobile Chromium, with axe WCAG A/AA scans) |
| `node scripts/check-deployment.mjs` | 17 of 17 checks passed on the production containers |
| `node scripts/backup.mjs` | Verified, detected a damaged and an incomplete backup, and restored a destroyed system with identical files |
| `node scripts/load-test.mjs 50 60` | 18,680 requests, no errors, 95% of reads under 50 ms with 50,000 projects in the database |
| `dotnet list package --vulnerable`, `scripts/audit-python.mjs` | None; one accepted exception for Pillow |

OSV.dev was also queried for real: it knew no problems in the packages of the templates on 2026-12-26.

The AI adapters are tested against simulated responses that follow the providers' current documentation. No request
has been sent to Anthropic or OpenAI. The local analyzer has only been checked on synthetic screens and Vilco's own
pages. There is no accuracy benchmark yet.

## Known limitations

Before a real deployment:

- Nobody outside this project has reviewed or attacked Vilco. The security tests are its own.
- An SMTP account, a domain, a database, storage and a second server for the execution service are needed.
- The encryption of data protection keys is optional and has no test.
- Caddy, the web server, has 9 known serious problems in its latest image, found on 2026-12-26. 8 need a new Caddy release.
- 53 serious problems in Debian packages of the Python image have no fix yet.
- Pillow has one known problem without a fix. Vilco cannot run into it, see `scripts/audit-python.mjs`.
- There is no malware scanner. Images are re-encoded before use, but the original upload is kept in storage.
- The sandbox shares the host's kernel. Unknown users need a stronger runtime on a separate host first ([0008](adr/0008-generation-and-sandbox.md)).

Smaller gaps:

- Archived projects cannot be reopened, and organizations and accounts cannot be renamed.
- People cannot leave an organization by themselves without deleting their account.
- Limits are the same for every organization. There are no plans, and AI cost is an estimate.
- Monitoring covers the API and its jobs. The Python services only write logs.
- The load test runs everything on one computer and does not include builds.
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
- The comparison looks for the elements in the Blueprint. Something the analysis missed, such as a card, only lowers the
  similarity and is not named.
- Repairs correct vertical spacing only. Sideways offsets, fonts, colors and failing checks are left to a developer.
- Pages are compared at the width of the design only.
- Cancelling does not stop a build that is already in the sandbox. Its result is discarded, within ten minutes.
- Blueprints approved before M4 have no measured colors or field connections, and those approved before M5 have no
  connected sign-in screens. Rebuild and approve them again first.
- Questions come from fixed rules. They do not cover updating records, relationships between records, or roles inside
  the generated application.
- Navigation and other control actions cannot be edited in a Blueprint draft. Change the answers and rebuild.
- Rebuilding a Blueprint discards edits made in the current draft.
- Text from a deleted design file remains in existing Blueprint versions until the project is deleted. The app says so.

## Decisions

See [adr](adr). Two differ from the pack:

- MinIO's public images were withdrawn in 2026, so a pinned Chainguard build is used ([0004](adr/0004-local-object-storage.md)).
- The API calls the Python services over HTTP instead of through RabbitMQ ([0006](adr/0006-design-analysis.md)).

## Needs a decision from the owner

- **AI provider key.** External analysis is approved and built, but needs a provider choice and an API key.
- **Limits and retention.** The numbers in [operations.md](operations.md) are assumptions.
- **SMTP account, domain and hosting**, before any deployment.

## Next actions

1. Deploy to a real server, and let someone else review the security.
2. M8: more adapters, and changes to existing code. Decide which one is worth the most first.
3. With an AI key: run external analysis on real screens and check quality and cost.
