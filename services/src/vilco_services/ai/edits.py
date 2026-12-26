"""
Applies search-and-replace edits from a model to source files. An edit must match exactly one place. Models
often get spaces wrong, so the match may ignore them, but it never chooses between two places.
"""

import json
from dataclasses import dataclass, field
from difflib import SequenceMatcher
from fnmatch import fnmatchcase
from typing import Annotated, Literal

from pydantic import Field

from ..contracts import Contract

MAX_FILES = 25
MAX_FILE_CHARACTERS = 400_000
# Short texts are easily found in the wrong place.
MIN_LOOSE_CHARACTERS = 12


class Edit(Contract):
    path: Annotated[str, Field(min_length=1, max_length=400)]
    action: Literal["replace", "create", "delete"]
    search: str
    replace: str


class FileChange(Contract):
    path: str
    kind: Literal["added", "modified", "deleted"]
    # None for deleted files.
    content: str | None


@dataclass
class Workspace:
    """The text files of a project. Lines end with a line feed only."""

    files: dict[str, str]
    # Paths that exist but may not be read or changed, with the reason.
    locked: dict[str, str] = field(default_factory=dict)
    # Patterns for paths that may not be created either.
    protected: list[str] = field(default_factory=list)

    def find_lock(self, path: str) -> str | None:
        if path in self.locked:
            return self.locked[path]
        name = path.rpartition("/")[2]
        for pattern in self.protected:
            if fnmatchcase(path, pattern) or ("/" not in pattern and fnmatchcase(name, pattern)):
                return "Vilco does not change this kind of file"
        return None


def is_safe(path: str) -> bool:
    parts = path.split("/")
    return (
        not any(character in path for character in '\\:*?"<>|\0\r\n')
        and not path.startswith("/")
        and all(part not in ("", ".", "..", ".git", "node_modules") for part in parts)
    )


def find_block(lines: list[str], block: list[str]) -> list[int]:
    """Exact lines first, then without spaces at the end, then without any spaces around."""
    for clean in (str, str.rstrip, str.strip):
        wanted = [clean(line) for line in block]
        found = [
            start
            for start in range(len(lines) - len(block) + 1)
            if [clean(line) for line in lines[start : start + len(block)]] == wanted
        ]
        if found:
            return found
    return []


def indentation(line: str) -> str:
    return line[: len(line) - len(line.lstrip())]


def shift(replacement: list[str], from_line: str, to_line: str) -> list[str]:
    """Moves the replacement when the model copied the block with another indentation."""
    old, new = indentation(from_line), indentation(to_line)
    if old == new:
        return replacement
    return [new + line[len(old) :] if line.strip() and line.startswith(old) else line for line in replacement]


def replace_loosely(content: str, search: str, replacement: str) -> tuple[str | None, int]:
    """
    Ignores every space and line break, for models that put the code on other lines. Returns the new content
    if exactly one place matches, and how many places do.
    """
    positions = [index for index, character in enumerate(content) if not character.isspace()]
    squeezed = "".join(content[index] for index in positions)
    wanted = "".join(search.split())
    if len(wanted) < MIN_LOOSE_CHARACTERS:
        return None, 0
    count = squeezed.count(wanted)
    if count != 1:
        return None, count
    start = squeezed.index(wanted)
    first, last = positions[start], positions[start + len(wanted) - 1]
    return content[:first] + replacement.strip() + content[last + 1 :], 1


def quote_closest(lines: list[str], block: list[str]) -> str:
    """The lines that look most like the search text, so that a model can copy them."""
    wanted = [line.strip() for line in block if line.strip()][:20]
    if not wanted:
        return ""
    scores = [
        sum(
            SequenceMatcher(None, line.strip(), other).quick_ratio()
            for line, other in zip(lines[at:], wanted, strict=False)
        )
        for at in range(len(lines))
    ]
    best = max(range(len(lines)), key=lambda at: scores[at])
    return json.dumps("\n".join(lines[max(0, best - 2) : best + len(block) + 2])[:1500], ensure_ascii=False)


def replace_once(content: str, search: str, replacement: str) -> tuple[str | None, str]:
    """Returns the new content, or None and what is wrong."""
    count = content.count(search)
    if count == 1:
        return content.replace(search, replacement), ""
    if count > 1:
        return None, f"the search text appears {count} times. Include more lines around it"
    lines, block = content.split("\n"), search.strip("\n").split("\n")
    found = find_block(lines, block)
    if len(found) == 1:
        start = found[0]
        new_lines = replacement.strip("\n").split("\n") if replacement.strip("\n") else []
        new_lines = shift(new_lines, block[0], lines[start])
        return "\n".join([*lines[:start], *new_lines, *lines[start + len(block) :]]), ""
    if not found:
        changed, count = replace_loosely(content, search, replacement)
        if changed is not None:
            return changed, ""
    count = max(count, len(found))
    if count > 1:
        return None, f"the search text appears {count} times. Include more lines around it"
    closest = quote_closest(lines, block)
    return (
        None,
        f"the search text is not in the file. The closest lines there are {closest}. Copy them exactly",
    )


def apply_edits(workspace: Workspace, edits: list[Edit]) -> tuple[list[FileChange], list[str]]:
    """Returns the changed files, and problems to tell the model. With a problem, nothing may be used."""
    current: dict[str, str | None] = dict(workspace.files)
    problems = []
    for number, edit in enumerate(edits, start=1):
        where = f"Edit {number} ({edit.path[:120]})"
        if not is_safe(edit.path):
            problems.append(f"{where}: this path is not allowed.")
            continue
        if lock := workspace.find_lock(edit.path):
            problems.append(f"{where}: {lock}. Leave it as it is.")
            continue
        content = current.get(edit.path)
        if edit.action == "create":
            if content is not None:
                problems.append(f"{where}: the file already exists. Use replace.")
            elif any(
                path.lower() == edit.path.lower() for path, value in current.items() if value is not None
            ):
                problems.append(f"{where}: a file with this name in other letters already exists.")
            else:
                current[edit.path] = edit.replace if edit.replace.endswith("\n") else f"{edit.replace}\n"
        elif content is None:
            problems.append(f"{where}: the file does not exist.")
        elif edit.action == "delete":
            current[edit.path] = None
        elif not edit.search.strip():
            problems.append(f"{where}: the search text is empty.")
        else:
            changed, problem = replace_once(content, edit.search, edit.replace)
            if changed is None:
                problems.append(f"{where}: {problem}.")
            else:
                current[edit.path] = changed
    changes = []
    for path, content in sorted(current.items()):
        if change := describe(path, workspace.files.get(path), content):
            changes.append(change)
    if len(changes) > MAX_FILES:
        problems.append(f"The change touches {len(changes)} files. At most {MAX_FILES} are allowed.")
    if any(change.content and len(change.content) > MAX_FILE_CHARACTERS for change in changes):
        problems.append("A file would become too long.")
    if not changes and not problems:
        problems.append("The edits change nothing.")
    return changes, problems


def describe(path: str, before: str | None, after: str | None) -> FileChange | None:
    if before == after:
        return None
    if before is None:
        return FileChange(path=path, kind="added", content=after)
    return FileChange(path=path, kind="deleted" if after is None else "modified", content=after)
