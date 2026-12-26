"""Starts one container per run and always removes it.

Projects enter through stdin and results leave through stdout, so the host file system is never shared.
Container isolation is not a complete boundary against hostile code. Set VILCO_SANDBOX_RUNTIME, for example to
runsc for gVisor, on hosts that run code from people you do not trust.
"""

import hashlib
import json
import logging
import os
import shutil
import subprocess
import threading
import time
import uuid
from collections.abc import Sequence
from dataclasses import dataclass, replace
from pathlib import Path
from typing import IO, Any

DEADLINE_LABEL = "vilco.sandbox.deadline"
MAX_OUTPUT_BYTES = 120 * 1024 * 1024
MAX_ERROR_BYTES = 64 * 1024
SERVICES = Path(__file__).resolve().parents[3]


@dataclass(frozen=True)
class Limits:
    seconds: int = 300
    memory: str = "3g"
    cpus: str = "2"
    processes: int = 400
    work_size: str = "512m"
    # SQL Server keeps its files here. Other images have no such folder.
    database_size: str | None = None
    # Packages of existing projects contain programs, for example compilers. Generated projects need none.
    runs_programs: bool = False


@dataclass(frozen=True)
class Profile:
    """A sandbox image, the files that define it, and what it may use."""

    image: str
    dockerfile: str
    inputs: tuple[str, ...]
    limits: Limits
    # Another script in the same image.
    entrypoint: str | None = None


WEB_TEMPLATE = "src/vilco_services/generation/templates/react"
NET_TEMPLATE = "src/vilco_services/generation/templates/aspnetcore"
RUNNER = ("sandbox/runner/package.json", "sandbox/runner/package-lock.json", "sandbox/runner/common.mjs")
WEB_PACKAGES = (f"{WEB_TEMPLATE}/package.json", f"{WEB_TEMPLATE}/package-lock.json")

REACT = Profile(
    "vilco-sandbox-react",
    "sandbox/react/Dockerfile",
    (
        "sandbox/react/Dockerfile.dockerignore",
        "sandbox/runner/react.mjs",
        "sandbox/runner/code.mjs",
        *RUNNER,
        *WEB_PACKAGES,
    ),
    Limits(),
)
# Existing projects bring their own packages. The image is the same.
CODE = Profile(
    REACT.image,
    REACT.dockerfile,
    REACT.inputs,
    Limits(seconds=780, memory="5g", cpus="4", processes=1000, work_size="3g", runs_programs=True),
    entrypoint="/opt/runner/code.mjs",
)
FULLSTACK = Profile(
    "vilco-sandbox-fullstack",
    "sandbox/fullstack/Dockerfile",
    (
        "sandbox/fullstack/Dockerfile.dockerignore",
        "sandbox/runner/fullstack.mjs",
        *RUNNER,
        *WEB_PACKAGES,
        f"{NET_TEMPLATE}/Directory.Packages.props",
        f"{NET_TEMPLATE}/dotnet-tools.json",
        f"{NET_TEMPLATE}/src/App.Api/packages.lock.json",
        f"{NET_TEMPLATE}/tests/App.Tests/packages.lock.json",
    ),
    Limits(seconds=600, memory="5g", cpus="4", processes=1000, work_size="1g", database_size="1g"),
)
PROFILES = {
    "react-tailwind": REACT,
    "react-aspnetcore-sqlserver": FULLSTACK,
    "aspnetcore-sqlserver": FULLSTACK,
}

log = logging.getLogger("vilco.sandbox")


class SandboxError(Exception):
    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


def image_reference(profile: Profile = REACT) -> str:
    """The tag depends on the image's inputs, so an outdated image is never used by accident."""
    digest = hashlib.sha256()
    for name in (profile.dockerfile, *profile.inputs):
        digest.update((SERVICES / name).read_bytes().replace(b"\r\n", b"\n"))
        digest.update(b"\0")
    return f"{profile.image}:{digest.hexdigest()[:16]}"


def docker(*arguments: str, timeout: int = 30) -> subprocess.CompletedProcess[str]:
    return subprocess.run(  # noqa: S603
        ["docker", *arguments],  # noqa: S607
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
        check=False,
    )


def find_cpu() -> str:
    """The processor of the containers, in the words of npm."""
    try:
        name = docker("version", "--format={{.Server.Arch}}").stdout.strip()
    except (OSError, subprocess.TimeoutExpired) as error:
        raise SandboxError("sandbox_unavailable", "Docker is not available.") from error
    return "arm64" if name == "arm64" else "x64"


def fit_cpus(limits: Limits) -> Limits:
    """Docker refuses to start a container that may use more processors than there are."""
    available = docker("info", "--format={{.NCPU}}").stdout.strip()
    if available.isdigit() and 0 < int(available) < float(limits.cpus):
        return replace(limits, cpus=available)
    return limits


def build_command(
    name: str, image: str, limits: Limits, deadline: int, entrypoint: str | None = None
) -> list[str]:
    runtime = os.environ.get("VILCO_SANDBOX_RUNTIME", "")
    owner = "nosuid,nodev,noexec,uid=10002,gid=10002,mode=0700"
    work = owner.replace("noexec", "exec") if limits.runs_programs else owner
    return [
        "docker",
        "run",
        "--rm",
        "--interactive",
        "--pull=never",
        f"--name={name}",
        f"--label={DEADLINE_LABEL}={deadline}",
        "--network=none",
        "--read-only",
        f"--tmpfs=/work:size={limits.work_size},{work}",
        "--tmpfs=/tmp:size=512m,nosuid,nodev,noexec,mode=1777",
        *([f"--tmpfs=/var/opt/mssql:size={limits.database_size},{owner}"] if limits.database_size else []),
        "--user=10002:10002",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges:true",
        "--ipc=private",
        "--hostname=sandbox",
        f"--memory={limits.memory}",
        f"--memory-swap={limits.memory}",
        f"--cpus={limits.cpus}",
        f"--pids-limit={limits.processes}",
        "--ulimit=nofile=8192:8192",
        "--ulimit=core=0",
        "--log-driver=none",
        *([f"--runtime={runtime}"] if runtime else []),
        *(["--entrypoint=node"] if entrypoint else []),
        image,
        *([entrypoint] if entrypoint else []),
    ]


def remove_expired() -> None:
    """Removes containers whose service crashed. Others may belong to a running service."""
    listed = docker(
        "ps",
        "-a",
        f"--filter=label={DEADLINE_LABEL}",
        f'--format={{{{.ID}}}} {{{{.Label "{DEADLINE_LABEL}"}}}}',
    )
    for line in listed.stdout.splitlines():
        container, _, deadline = line.partition(" ")
        if deadline.isdigit() and int(deadline) < time.time():
            docker("rm", "-f", container)
            log.warning("Removed abandoned sandbox %s", container)


class Reader(threading.Thread):
    """Collects a stream up to a limit, then keeps draining it so the process does not block."""

    def __init__(self, stream: IO[bytes], limit: int) -> None:
        super().__init__(daemon=True)
        self._stream = stream
        self._limit = limit
        self.content = bytearray()
        self.overflowed = False
        self.start()

    def run(self) -> None:
        while chunk := self._stream.read1(65536):  # type: ignore[attr-defined]
            if len(self.content) + len(chunk) > self._limit:
                self.overflowed = True
            else:
                self.content.extend(chunk)


def write_input(
    stream: IO[bytes], request: dict[str, Any], attachments: Sequence[Path] | None, name: str
) -> None:
    """Runs beside the time limit, because a container that does not read would block it."""
    try:
        body = json.dumps(request).encode()
        if attachments is not None:
            stream.write(len(body).to_bytes(4, "big"))
        stream.write(body)
        for path in attachments or ():
            with path.open("rb") as content:
                shutil.copyfileobj(content, stream)
        stream.close()
    except OSError:
        log.warning("Sandbox %s stopped before reading its input", name)


def run_project(
    request: dict[str, Any],
    limits: Limits | None = None,
    profile: Profile = REACT,
    attachments: Sequence[Path] | None = None,
) -> dict[str, Any]:
    """With attachments, even with none of them, the length of the JSON comes first, and the files follow."""
    limits = limits or profile.limits
    image = image_reference(profile)
    try:
        if docker("image", "inspect", image).returncode != 0:
            raise SandboxError("sandbox_missing", "The sandbox image is not built.")
        limits = fit_cpus(limits)
        remove_expired()
    except (OSError, subprocess.TimeoutExpired) as error:
        raise SandboxError("sandbox_unavailable", "Docker is not available.") from error

    name = f"vilco-sandbox-{uuid.uuid4().hex}"
    started = time.monotonic()
    command = build_command(name, image, limits, int(time.time()) + limits.seconds + 60, profile.entrypoint)
    process = subprocess.Popen(  # noqa: S603
        command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE
    )
    assert process.stdin and process.stdout and process.stderr  # noqa: S101 - narrows the types
    output = Reader(process.stdout, MAX_OUTPUT_BYTES)
    errors = Reader(process.stderr, MAX_ERROR_BYTES)
    timed_out = False
    try:
        writer = threading.Thread(
            target=write_input, args=(process.stdin, request, attachments, name), daemon=True
        )
        writer.start()
        process.wait(timeout=limits.seconds)
    except subprocess.TimeoutExpired:
        timed_out = True
    finally:
        # Harmless after a normal exit. Otherwise nothing may keep running.
        docker("rm", "-f", name)
        process.wait(timeout=30)
        output.join(timeout=30)
        errors.join(timeout=30)

    seconds = time.monotonic() - started
    log.info("Sandbox %s ended with code %s after %.1f s", name, process.returncode, seconds)
    if timed_out:
        raise SandboxError("sandbox_timeout", f"The build was stopped after {limits.seconds} seconds.")
    if output.overflowed:
        raise SandboxError("sandbox_output", "The build produced too much output.")
    if process.returncode != 0:
        detail = errors.content.decode("utf-8", "replace").strip()[-500:]
        log.warning("Sandbox %s failed: %s", name, detail)
        raise SandboxError("sandbox_crashed", "The build stopped unexpectedly or reached a resource limit.")
    try:
        result = json.loads(output.content)
    except ValueError as error:
        raise SandboxError("sandbox_output", "The build result was not readable.") from error
    if not isinstance(result, dict):
        raise SandboxError("sandbox_output", "The build result was not readable.")
    return result
