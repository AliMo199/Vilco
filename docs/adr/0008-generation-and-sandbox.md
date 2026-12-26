# 0008: Code generation and the sandbox

Status: accepted for development. Review before running code from untrusted users.

## Generation uses templates, not a model

The React adapter (`react-tailwind` 1.0.0) is a pure function from Blueprint to files, so the same Blueprint gives the
same project. Design text can only enter files through the escaping functions in `generation/text.py`. Values written
without escaping, such as names, paths and colors, must match strict patterns.

Layout turns measured boxes into rows, columns and widths, not fixed positions. Behavior comes only from the Blueprint.
Anything undecided stays visible in the page, the README and the quality report. Without a backend, records are kept in
the browser and labelled as demo data.

## Generated code runs only in the sandbox

Each build gets its own container, which is always removed afterwards:

- no network, no mounted folders, no environment variables, no Docker socket
- read-only system, with size-limited temporary folders
- non-root user, no capabilities, no privilege escalation
- limits: 2 CPUs, 3 GB memory, 400 processes, 5 minutes, 120 MB of output

Projects enter through stdin and results leave through stdout. The commands are fixed in the image. Packages are
installed when the image is built, from the same lockfile that generated projects use, and the image tag is a hash of
its inputs. `services/tests/test_sandbox.py` attacks these limits from inside.

Results come from the same container as the code under test, so that code could falsify them. The API requires every
expected check to report a pass, and re-encodes pictures from the sandbox. This protects against broken projects, not
against a deliberately malicious generator.

**Remaining risk.** Containers share the host's kernel. Before unknown users can influence generated code, run the
execution service on its own host with a stronger runtime, such as gVisor (`VILCO_SANDBOX_RUNTIME=runsc`). That
setting has not been tested here. Chromium runs without its own sandbox, because it would need privileges that the
container does not have.

## The execution service needs Docker

It runs directly on a host, not in `compose.yaml`, because mounting the Docker socket into a container would give that
container control of the host. Whoever holds its service key can start sandboxes, so keep it on a private network.

## Pages are shown as pictures

There is no live preview. Showing untrusted pages interactively needs a separate domain and gateway, and sharing
previews needs the owner's approval according to the pack.

## Downloads

The ZIP holds the source, lockfile, tests, README, notices, Blueprint, quality report, and a manifest with a hash of
every file. Files are checked for unsafe paths and credentials before they are built. The finished archive is opened
again and compared before it is offered through a five-minute link.
