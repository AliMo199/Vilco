# 0007: Requirements and Blueprints

Status: accepted

## Questions come from rules

The API plans questions from the reviewed analysis with fixed rules. It asks about the kind of application, access,
forms, lists, controls and payments, and asks once about a control that repeats across screens. No AI provider is
needed. A model could later suggest more questions behind the same interface.

Questions have stable keys, so answers survive a new analysis. An answer that points to a removed screen is asked again.
Undecided is always a valid answer. It becomes an assumption that stays visible in the Blueprint.

## Blueprints contain confirmed behavior only

The assembler uses accepted navigation, answers and manual requirements. It never invents behavior from a label.
Password fields are not copied into records. Without an answer about access, operations require signing in.

Only the application details, scope, addresses, records and operations can be edited. Everything else is derived from
the review and answers, so the server ignores attempts to change it. Rebuilding replaces the current draft.

## Validation

`contracts/blueprint/1.0.0/blueprint.schema.json` is an unchanged copy of the pack's schema. Its `dataModel`, `api`,
`architecture` and `quality` sections are open objects, so typed parsing and semantic rules define their shape. Errors
block approval, including unanswered questions. Warnings do not.

## Approved versions are immutable

Four checks protect them: the domain model, a SQL Server trigger, a content hash verified on every read, and an
approval request that must name the hash the user reviewed.

Deleting a design file does not remove its text from existing Blueprint versions. That conflicts with immutability and
needs a decision before retention rules are built in M7.

## Schema validator

`JsonSchema.Net` is pinned to 8.0.4, its last MIT release. From version 9 it needs a paid maintenance fee for
revenue-generating users. Version 8 gets no more fixes, so review this before M7. `Corvus.Json.Validator` (Apache 2.0)
is an alternative, but compiles generated code at runtime.
