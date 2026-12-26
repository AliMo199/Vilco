"""
Changes existing code on request, in at most two questions to the model: which files matter, and what to
change. When everything fits into the model at once, the first question is skipped.
"""

import json
import random
import re
import time
from collections.abc import Callable
from importlib.resources import files
from typing import Annotated, Any

from pydantic import Field, ValidationError

from ..contracts import AiConnection, Contract, ModelExecution
from .edits import Edit, FileChange, Workspace, apply_edits
from .providers import JsonObject, Price, Prompt, Provider, Reply, parse_json

PROMPT_VERSION = "code_change.v1"
INSTRUCTIONS = files(__package__).joinpath("prompts", f"{PROMPT_VERSION}.md").read_text(encoding="utf-8")
SELECT_INSTRUCTIONS = files(__package__).joinpath("prompts", "code_select.v1.md").read_text(encoding="utf-8")
# Code has more tokens for each character than prose.
CHARACTERS_PER_TOKEN = 3
# Room for the instructions, the schema and the answer.
RESERVED_TOKENS = 5_000
MAX_SELECTED = 12
MAX_LISTED = 1_500
MAX_RETRY_DELAY_SECONDS = 20.0


class CodeFile(Contract):
    path: Annotated[str, Field(min_length=1, max_length=400)]
    content: str


class LockedFile(Contract):
    path: Annotated[str, Field(min_length=1, max_length=400)]
    reason: Annotated[str, Field(max_length=200)]
    # Missing when the model must not see the content, for example because it holds a password.
    content: str | None = None


class CodeChangeRequest(Contract):
    connection: AiConnection
    context_tokens: Annotated[int, Field(ge=4_000, le=2_000_000)]
    request: Annotated[str, Field(min_length=1, max_length=8_000)]
    files: Annotated[list[CodeFile], Field(max_length=20_000)]
    locked: Annotated[list[LockedFile], Field(max_length=20_000)]
    protected: Annotated[list[str], Field(max_length=100)]
    # What went wrong after an earlier attempt. The files then already contain that attempt.
    feedback: Annotated[str, Field(max_length=40_000)] | None = None
    changed_paths: Annotated[list[str], Field(max_length=100, default_factory=list)]


class CodeChangeResponse(Contract):
    """Executions are returned on failure too, so their cost is always recorded."""

    summary: str
    changes: list[FileChange]
    # The model's reason when it could not do what was asked.
    problem: str | None
    failure_code: str | None
    retryable: bool
    executions: list[ModelExecution]


class Selection(Contract):
    paths: Annotated[list[str], Field(max_length=100)]


class Proposal(Contract):
    summary: Annotated[str, Field(max_length=4_000)]
    problem: Annotated[str, Field(max_length=2_000)] | None
    edits: Annotated[list[Edit], Field(max_length=100)]


def strict_object(properties: JsonObject) -> JsonObject:
    return {
        "type": "object",
        "properties": properties,
        "required": list(properties),
        "additionalProperties": False,
    }


STRING: JsonObject = {"type": "string"}
SELECT_SCHEMA = strict_object({"paths": {"type": "array", "items": STRING}})
CHANGE_SCHEMA = strict_object(
    {
        "summary": STRING,
        "problem": {"anyOf": [STRING, {"type": "null"}]},
        "edits": {
            "type": "array",
            "items": strict_object(
                {
                    "path": STRING,
                    "action": {"type": "string", "enum": ["replace", "create", "delete"]},
                    "search": STRING,
                    "replace": STRING,
                }
            ),
        },
    }
)


def words(text: str) -> set[str]:
    """Also splits names such as signInButton, so that "sign in" finds them."""
    parts = re.findall(r"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\d+", text)
    return {part.lower() for part in parts if len(part) > 2}


def rank(request: CodeChangeRequest) -> list[str]:
    """Orders the files by how much they have to do with the request, as a hint for the model."""
    wanted = words(request.request)
    changed = set(request.changed_paths)
    named = request.request.lower()
    scores = {}
    for file in request.files:
        name = file.path.rpartition("/")[2].lower()
        score = 1000 * (file.path in changed) + 200 * (name in named) + 200 * (file.path.lower() in named)
        score += 100 * ((request.feedback or "").count(file.path) > 0)
        score += 10 * len(wanted & words(file.path))
        found = words(file.content[:50_000]) & wanted
        scores[file.path] = score + 2 * len(found)
    return sorted(scores, key=lambda path: (-scores[path], path))


def show(files: list[CodeFile], locked: list[LockedFile]) -> str:
    """JSON strings, so that no text in a file can look like the end of the file."""
    shown: list[JsonObject] = [{"path": file.path, "content": file.content} for file in files]
    shown += [
        {"path": file.path, "content": file.content, "locked": file.reason}
        for file in locked
        if file.content is not None
    ]
    return "\n".join(json.dumps(item, ensure_ascii=False) for item in shown)


def find_places(feedback: str, files: dict[str, str]) -> list[str]:
    """The lines that a compiler or linter points at, because models are bad at counting lines."""
    places: dict[tuple[str, int], str] = {}
    for path, content in files.items():
        lines = content.split("\n")
        for match in re.finditer(re.escape(path) + r"[(:](\d{1,6})", feedback):
            number = int(match[1])
            if 0 < number <= len(lines) and len(places) < 20:
                text = json.dumps(lines[number - 1][:300], ensure_ascii=False)
                places[path, number] = f"{path}, line {number}: {text}"
    return list(places.values())


class CodeEditor:
    def __init__(self, provider: Provider, price: Price, sleep: Callable[[float], None] = time.sleep) -> None:
        self._provider = provider
        self._price = price
        self._sleep = sleep
        self._executions: list[ModelExecution] = []

    def change(self, request: CodeChangeRequest) -> CodeChangeResponse:
        budget = (request.context_tokens - RESERVED_TOKENS) * CHARACTERS_PER_TOKEN
        ranked = rank(request)
        chosen = self._choose_files(request, ranked, budget)
        if isinstance(chosen, Reply):
            return self._fail(chosen)
        by_path = {file.path: file for file in request.files}
        locked = {file.path: file for file in request.locked}
        shown = show(
            [by_path[path] for path in chosen if path in by_path],
            [locked[path] for path in chosen if path in locked],
        )
        workspace = Workspace(
            {file.path: file.content for file in request.files},
            {file.path: file.reason for file in request.locked},
            request.protected,
        )
        text = (
            f"<files>\n{shown}\n</files>\n"
            f"<other_paths>\n{self._list(request, ranked, set(chosen), budget // 10)}\n</other_paths>\n"
        )
        text += f"<request>\n{request.request}\n</request>"
        if request.feedback:
            # Models follow what comes last, so the failed check has to come after the request.
            log = json.dumps(request.feedback[-(budget // 6) :], ensure_ascii=False)
            places = "\n".join(find_places(request.feedback, workspace.files))
            text += (
                f"\n<check_results>\n{log}\n</check_results>\n<places>\n{places}\n</places>\n"
                "Your change for this request is already in the files. It makes these checks fail.\n"
                "Correct your change, so that these checks pass and the request stays fulfilled. "
                "An answer without edits is wrong."
            )

        question = text
        for attempt in range(2):
            reply = self._ask(Prompt(INSTRUCTIONS, question, CHANGE_SCHEMA), PROMPT_VERSION)
            if reply.outcome != "succeeded":
                return self._fail(reply)
            problems, proposal, changes = self._read(reply.text, workspace)
            if proposal is not None and not problems:
                return self._respond(proposal.summary, changes, proposal.problem if not changes else None)
            self._executions[-1] = self._executions[-1].model_copy(update={"outcome": "invalid_output"})
            if attempt == 0:
                listed = "\n".join(f"- {problem}" for problem in problems[:20])
                question = f"{text}\nAn earlier answer was rejected. Avoid these problems:\n{listed}"
        return CodeChangeResponse(
            summary="",
            changes=[],
            problem=None,
            failure_code="ai_invalid_output",
            retryable=False,
            executions=self._executions,
        )

    def _choose_files(self, request: CodeChangeRequest, ranked: list[str], budget: int) -> list[str] | Reply:
        contents: dict[str, str | None] = {file.path: file.content for file in request.files}
        contents |= {file.path: file.content for file in request.locked}
        sizes = {
            path: len(content) + len(path) + 40 for path, content in contents.items() if content is not None
        }
        if sum(sizes.values()) <= budget * 0.8:
            return [*ranked, *(file.path for file in request.locked if file.path in sizes)]
        wanted = [path for path in request.changed_paths if path in sizes]
        if not request.feedback:
            listing = self._list(request, ranked, set(), budget // 2)
            question = f"<paths>\n{listing}\n</paths>\n<request>\n{request.request}\n</request>"
            reply = self._ask(Prompt(SELECT_INSTRUCTIONS, question, SELECT_SCHEMA), "code_select.v1")
            if reply.outcome != "succeeded":
                return reply
            try:
                wanted += Selection.model_validate(parse_json(reply.text)).paths[:MAX_SELECTED]
            except ValidationError:
                self._executions[-1] = self._executions[-1].model_copy(update={"outcome": "invalid_output"})
        # The model's choice first, then what looks related, as far as there is room.
        chosen: list[str] = []
        left = budget * 0.8
        for path in dict.fromkeys([*wanted, *ranked[:MAX_SELECTED]]):
            if path in sizes and sizes[path] <= left:
                chosen.append(path)
                left -= sizes[path]
        return chosen

    @staticmethod
    def _list(request: CodeChangeRequest, ranked: list[str], without: set[str], limit: int) -> str:
        names = [path for path in ranked if path not in without]
        names += [file.path for file in request.locked if file.path not in without]
        listed: list[str] = []
        for name in names[:MAX_LISTED]:
            limit -= len(name) + 1
            if limit < 0:
                break
            listed.append(json.dumps(name, ensure_ascii=False))
        return "\n".join(listed)

    @staticmethod
    def _read(text: str, workspace: Workspace) -> tuple[list[str], Proposal | None, list[FileChange]]:
        value: Any = parse_json(text)
        if value is None:
            return ["The answer was not a JSON object."], None, []
        try:
            proposal = Proposal.model_validate(value)
        except ValidationError as error:
            details = error.errors(include_input=False, include_url=False)
            return (
                [f"{'.'.join(map(str, detail['loc']))}: {detail['msg']}" for detail in details[:10]],
                None,
                [],
            )
        if not proposal.edits and proposal.problem:
            return [], proposal, []
        changes, problems = apply_edits(workspace, proposal.edits)
        return problems, proposal, changes

    def _ask(self, prompt: Prompt, version: str) -> Reply:
        for attempt in range(self._provider.max_retries + 1):
            reply = self._provider.send(prompt)
            self._executions.append(
                ModelExecution(
                    provider=self._provider.name,
                    model=self._provider.model,
                    prompt_version=version,
                    outcome=reply.outcome,
                    input_tokens=reply.input_tokens,
                    output_tokens=reply.output_tokens,
                    estimated_cost_usd=self._price.cost(reply.input_tokens, reply.output_tokens),
                    latency_ms=reply.latency_ms,
                    request_id=reply.request_id,
                )
            )
            if reply.outcome != "unavailable" or attempt == self._provider.max_retries:
                break
            backoff = 2 ** (attempt + 1) * random.uniform(0.75, 1.25)  # noqa: S311
            self._sleep(min(reply.retry_after_seconds or backoff, MAX_RETRY_DELAY_SECONDS))
        return reply

    def _respond(self, summary: str, changes: list[FileChange], problem: str | None) -> CodeChangeResponse:
        return CodeChangeResponse(
            summary=summary,
            changes=changes,
            problem=problem,
            failure_code=None,
            retryable=False,
            executions=self._executions,
        )

    def _fail(self, reply: Reply) -> CodeChangeResponse:
        return CodeChangeResponse(
            summary="",
            changes=[],
            problem=None,
            failure_code=f"ai_{reply.outcome}",
            retryable=reply.outcome == "unavailable",
            executions=self._executions,
        )
