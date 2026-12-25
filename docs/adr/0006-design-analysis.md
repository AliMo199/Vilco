# 0006: Design analysis

Status: accepted

## The API calls the Python services over HTTP

The architecture document routes analysis work to Python through RabbitMQ. Instead, the API's job worker calls two
stateless services. Job state, leases, retries, cancellation, consent and budgets already live in SQL Server, and a
second queue would need its own recovery and callback path. The services also need no database, storage or broker
credentials this way. `DesignAnalysisRequested` and `DesignAnalysisCompleted` are still published for other consumers.
Revisit this if analysis needs to scale separately from the API's workers.

## Two services with different risks

- The **design processor** decodes untrusted images. Its only secret is the key that callers must present.
- The **AI orchestrator** holds the provider key and calls the internet. It never receives an original upload.

Their containers run as a non-root user with a read-only filesystem, no capabilities, and memory, CPU and process
limits. Production must also deny the design processor outbound access.

## Measurements before interpretation

OCR and shape detection measure each screen first. Local analysis then applies fixed rules, and external analysis asks
a model. The model must cite measurement IDs, and measured geometry replaces its estimates. Results are checked by the
provider's schema, by Python, and again by the API. An invalid answer gets one correction attempt.

"Observed" means an element rests on a measurement. Its type is still a judgement until the user accepts it.

## External providers

Anthropic and OpenAI are supported through configuration. Screens are sent only when an organization admin has allowed
that specific provider, and this is checked again just before each request. OpenAI requests set `store: false`.
Every request is recorded with its tokens and estimated cost, including failed ones. The cost limit is checked before
each screen, so screens already in progress can exceed it.
