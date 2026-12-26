# 0010: Quality checks and repair

Status: accepted

## Where the checks run

Tests, linters and the browser run inside the sandbox, as before. Generated projects now also stop on unsafe code: the
.NET security analyzers are all on, and ESLint refuses `eval` and raw HTML.

A new step, `generation.inspect`, runs after the build and outside the sandbox. It compares pages and looks up
packages. It never runs generated code. Neither result can block the download, and if a service is missing the report
says "not run".

## Comparing pages with designs

The design processor's `/v1/compare` scales the design to the width of the page. It then:

- finds each element of the Blueprint on the page, by its text or its shape
- reports missing elements and differences in position, size, text size and color
- measures structural similarity where either picture shows something, so empty background does not raise the score
- draws a picture with the differences in red

Similarity is strict. Another font or a few pixels of offset lower it a lot, so good pages reach about 65%. It serves to
compare two versions, and the page says so. The check passes only without any difference.

Difference pictures show outlines of the design, so deleting a design deletes them too.

## Repairs

A user asks for a repair. It builds the same Blueprint again with corrected vertical spacing, taken from the measured
offsets. It is a new version: all checks run again and must pass, and the version before it stays available.

- There are at most two attempts for each generated version. Cancelled ones do not count.
- A repair counts as better only if similarity rises by at least one percentage point on average, no page loses more
  than five, and no other check gets worse. Otherwise the user is sent back to the version before.
- The generator accepts only distances for known components, so a repair cannot change behavior, tests or checks.
- Repairs use no AI model and cost only computing time.

Failing builds and tests are not repaired. The generator is deterministic, so such a failure is a mistake in Vilco's
templates. Repairs by an AI model need a provider key and their own decision.

## Known problems in packages

The sandbox has no network, so the API asks OSV.dev, a free public database. It sends names and versions of public
packages from Vilco's templates, and nothing about users, projects or designs. Answers are kept for six hours. Set
`DependencyScan:Enabled` to `false` to turn it off.

## Telemetry of the text reader

Official ONNX Runtime builds report usage to Microsoft by default. The Python package turns this off before the library
loads, with `ORT_DISABLE_TELEMETRY`. A test guards it.
