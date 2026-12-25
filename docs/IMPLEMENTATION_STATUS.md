# Vilco implementation status

Last updated: 2026-12-26

## Current milestone

M0 and M1 meet their exit criteria on a developer machine. M2 has not started.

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
| M2 Visual intelligence | Not started | |
| M3 Requirements and Blueprint | Not started | |
| M4 Frontend generation | Not started | |
| M5 Backend/fullstack generation | Not started | |
| M6 QA and repair | Not started | |
| M7 Production hardening | Not started | |
| M8 Stack expansion | Not started | |

## Working today

- Registration, sign-in, lockout, email confirmation, password reset
- Organizations with Viewer, Member, Admin and Owner roles, and last-owner protection
- Projects: create, list, edit with conflict detection, archive, activity history
- Design uploads: content checks, size and dimension limits, deduplication, verification, preview, deletion
- Leased background jobs with retry, crash recovery and cancellation (API only; the web app has no jobs view)
- Transactional outbox, published to RabbitMQ
- Health checks, correlation IDs, Problem Details, OpenAPI (Development only)

## Test evidence

Run on 2026-12-26 on Windows 11 with .NET SDK 11.0.101 and Node.js 26.15.1.

| Command | Result |
|---|---|
| `dotnet build Vilco.slnx --no-incremental` | 0 warnings, 0 errors (warnings are errors) |
| `dotnet format Vilco.slnx --verify-no-changes` | No changes |
| `dotnet ef migrations has-pending-model-changes` | None |
| `node scripts/test-services.mjs` | 65 passed, 0 skipped (34 unit, 31 integration) on SQL Server 2025, RabbitMQ and MinIO |
| `npm audit`, `npm run lint`, `npm run build` | 0 vulnerabilities, clean, built |
| `npm test` | 5 passed |
| `npm run e2e` | 6 passed (3 flows on desktop and mobile Chromium, with axe WCAG A/AA scans on 5 screens) |

The integration tests cover cross-tenant access to every project, asset, job and member endpoint, role limits, forged
and oversized uploads, concurrent workers, expired leases, tampered content, storage failure and broker failure.

## Known limitations

Blocking a production deployment:

- There is no production email provider, so the API refuses to start outside Development and Testing.
- There is no malware scanner. Images are identified and measured, but not decoded or re-encoded until M2.
- Data protection keys need `DataProtection:KeysDirectory` on shared, protected storage. They are not encrypted at rest.
- The API does not process forwarded headers. Behind a proxy, all users would share one sign-in rate limit.

Smaller gaps:

- Only sign-in, account and add-member requests are rate limited. Uploads are limited per project, not per user.
- Archived projects cannot be reopened, and organizations and accounts cannot be renamed or deleted.
- RabbitMQ events have no consumers yet, so the broker discards them after accepting them.
- TypeScript types are written by hand from the API contracts. Generate them before the contract grows in M2.
- Thumbnails are the original images. Smaller variants come with M2 normalization.
- Dispatched outbox messages, finished jobs and audit events are never pruned (M7).

## Decisions

See [adr](adr). The pack's MinIO requirement needed a change: its public images were withdrawn in 2026
([0004](adr/0004-local-object-storage.md)).

## Needs a decision from the owner

- **AI provider for M2.** Sending users' screenshots to a third party needs disclosure and consent, and costs money per
  image. Until this is decided, M2 can be built with a deterministic local provider behind the same interface.
- **Email provider**, before any deployment.

## Next actions

1. M2: Python design processor consuming `DesignUploadAccepted`; decode and re-encode images in a restricted container.
2. M2: provider-neutral vision and OCR interfaces, analysis artifacts, inbox deduplication, cost records.
3. M2: review screen for screens, regions, text and tokens.
4. M3: semantic Blueprint validation and immutable versions.
