# 0013: Changing existing code

Status: accepted

A project now starts either from pictures of screens or from existing code. For code, a person uploads a ZIP, asks for a
change in words, reads the result as a diff, and accepts or discards it. Accepting creates the next version. Nothing else
changes the code.

## The archive stays the source of truth

Vilco never unpacks an archive to disk. A new version is a copy of the last archive with the edited files replaced, so all
other files stay byte for byte the same, with their dates. Line endings and byte order marks of edited files are kept,
also in files that mix them. Every change can be downloaded as a patch, and tests apply such patches with Git.

Archives are untrusted: names that point elsewhere, links, names that differ only in case, and archives that unpack to more
than 300 MB are refused. Sizes are counted while reading, because the ones in the archive can lie.

## What the AI model may see and change

- Files that can hold passwords never go to a model or into the sandbox. They are recognized by name and by content. The
  person sees the list.
- Existing tests may only change if the person says so. New tests are always allowed.
- Files that decide what is installed, how strict the checks are, or what runs elsewhere cannot change: package and lock
  files, settings of linters and type checkers, CI, Git and environment files. So Vilco cannot add packages yet.
- New lines that switch a check off, such as `@ts-ignore`, are pointed out.
- The model answers with search-and-replace edits. An edit has to match exactly one place. The AI service checks this and
  asks for one correction. The platform then checks every rule again, because it does not trust the answer.
- Text in the code can try to give the model instructions. The worst it can achieve is a bad proposal inside these limits,
  which a person still has to accept.

## Checks

The scripts `typecheck`, `lint`, `test` and `build` of npm projects run before and after a change. If one that passed
before fails, the model gets the output and another try, at most twice. After that the person sees the change with a clear
warning. A check that already failed before is not held against the change.

The sandbox still has no network. The execution service, outside the sandbox, downloads the packages that the lockfile
names. It accepts only the public npm registry and only files that match their sha512 checksum, runs nothing, and passes
them in. A small registry inside the container serves them to `npm ci`, and install scripts stay off. The registry learns
which public packages a project uses, as with every `npm ci`.

Existing projects bring their own programs, such as compilers, so for them the working folder may contain programs. All
other limits are the same as for generated projects.

Other languages can be changed, but nothing checks the result, and the page says so.

Passing checks do not prove that a change does what was asked. In a trial with a small local model, two of four proposals
passed every check and were still wrong. The page says so, and only a person can accept a change.
