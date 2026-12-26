"""Attacks the sandbox from inside. Skipped, not passed, where Docker or the image is missing."""

import json
import subprocess
from typing import Any

import pytest
from sample_blueprint import HOSTILE, create_blueprint

from vilco_services.execution.sandbox import (
    Limits,
    SandboxError,
    build_command,
    docker,
    image_reference,
    run_project,
)
from vilco_services.generation.app import generate
from vilco_services.generation.blueprint import Blueprint


def is_ready() -> bool:
    try:
        return docker("image", "inspect", image_reference()).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return False


needs_sandbox = pytest.mark.skipif(not is_ready(), reason="Run: python -m vilco_services.execution.image")


def create_request(document: dict[str, Any] | None = None) -> dict[str, Any]:
    result = generate(Blueprint.model_validate(document or create_blueprint()))
    return result.model_dump(mode="json", by_alias=True, include={"files", "pages"})


def with_config(code: str) -> dict[str, Any]:
    """The build tool runs its configuration file, so this code runs inside the sandbox."""
    request = create_request()
    config = next(file for file in request["files"] if file["path"] == "vite.config.ts")
    config["content"] = code + "\nexport default {};\n"
    return request


def leftover_containers() -> str:
    return docker("ps", "-aq", "--filter=name=vilco-sandbox-").stdout.strip()


def test_every_restriction_is_on_the_command_line() -> None:
    command = build_command("name", "image", Limits(), 1)
    assert {
        "--rm", "--pull=never", "--network=none", "--read-only", "--user=10002:10002", "--cap-drop=ALL",
        "--security-opt=no-new-privileges:true", "--memory=3g", "--memory-swap=3g", "--cpus=2", "--pids-limit=400",
    } <= set(command)  # fmt: skip
    assert not any(
        part.startswith(("-v", "--volume", "--mount", "--privileged", "-e", "--env")) for part in command
    )


@needs_sandbox
@pytest.mark.parametrize("text", ["Member desk", HOSTILE], ids=["normal", "hostile"])
def test_generated_projects_pass_every_check(text: str) -> None:
    result = run_project(create_request(create_blueprint(text, text)))
    failures = {check["name"]: check["log"] for check in result["checks"] if check["status"] != "passed"}
    assert failures == {}
    assert [check["name"] for check in result["checks"]] == [
        "typecheck", "lint", "test", "build", "pages", "accessibility",
    ]  # fmt: skip
    assert [capture["screenId"] for capture in result["captures"]] == ["a", "b"]


@needs_sandbox
def test_code_inside_cannot_reach_anything() -> None:
    probe = """
import { execSync } from "node:child_process";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { connect } from "node:net";
import { networkInterfaces } from "node:os";
const attempt = (action: () => unknown) => { try { return action() ?? "ALLOWED"; } catch (error) { return (error as { code?: string }).code ?? "failed"; } };
const reach = (host: string, port: number) => new Promise((resolve) => {
  const socket = connect({ host, port, timeout: 2000 });
  socket.on("connect", () => resolve("CONNECTED"));
  socket.on("timeout", () => resolve("timeout"));
  socket.on("error", (error) => resolve((error as { code?: string }).code));
});
const status = readFileSync("/proc/self/status", "utf8");
console.log("PROBE" + JSON.stringify({
  uid: process.getuid?.(),
  capabilities: /CapEff:\\s*(\\w+)/.exec(status)?.[1],
  noNewPrivileges: /NoNewPrivs:\\s*(\\d)/.exec(status)?.[1],
  environment: Object.keys(process.env).sort(),
  interfaces: Object.keys(networkInterfaces()),
  dockerSocket: existsSync("/var/run/docker.sock"),
  writeSystem: attempt(() => writeFileSync("/opt/app/x", "x")),
  writeEtc: attempt(() => writeFileSync("/etc/x", "x")),
  becomeRoot: attempt(() => execSync("su -c id root </dev/null", { stdio: "pipe" }).toString()),
  internet: await reach("1.1.1.1", 443),
  metadata: await reach("169.254.169.254", 80),
  host: await reach("host.docker.internal", 5080),
}) + "END");
process.exit(1);
"""
    result = run_project(with_config(probe))
    log = next(check["log"] for check in result["checks"] if check["name"] == "build")
    found = json.loads(log[log.index("PROBE") + 5 : log.index("END")])
    assert found["uid"] == 10002
    assert (int(found["capabilities"], 16), found["noNewPrivileges"]) == (0, "1")
    assert set(found["environment"]) <= {"CI", "HOME", "NODE_ENV", "NO_COLOR", "PATH", "VITE_USER_NODE_ENV"}
    assert found["interfaces"] == ["lo"]
    assert found["dockerSocket"] is False
    assert (found["writeSystem"], found["writeEtc"]) == ("EROFS", "EROFS")
    assert found["becomeRoot"] == "failed" or "uid=0" not in str(found["becomeRoot"])
    assert "CONNECTED" not in (found["internet"], found["metadata"], found["host"])


@needs_sandbox
@pytest.mark.parametrize(
    ("code", "limits", "expected"),
    [
        ("while (true) {}", Limits(seconds=12), "sandbox_timeout"),
        (
            "import { writeFileSync } from 'node:fs';\nwriteFileSync('/proc/1/fd/1', 'forged');",
            Limits(seconds=120),
            "sandbox_output",
        ),
        ("process.kill(1, 'SIGKILL'); process.kill(process.ppid, 'SIGKILL');", Limits(seconds=120), None),
    ],
    ids=["endless-loop", "forged-output", "kill-runner"],
)
def test_misbehaving_code_is_contained(code: str, limits: Limits, expected: str | None) -> None:
    try:
        result = run_project(with_config(code), limits)
        assert expected is None
        assert any(check["status"] == "failed" for check in result["checks"])
    except SandboxError as error:
        assert error.code == (expected or "sandbox_crashed")
    assert leftover_containers() == ""


@needs_sandbox
def test_memory_disk_and_process_limits_hold() -> None:
    greedy = """
import { spawn } from "node:child_process";
import { writeFileSync, appendFileSync } from "node:fs";
let disk = "UNLIMITED";
try { const block = Buffer.alloc(64e6); for (let index = 0; index < 40; index += 1) appendFileSync("/work/big", block); }
catch (error) { disk = (error as { code: string }).code; }
writeFileSync("/work/big", "");
let failures = 0;
const children = Array.from({ length: 700 }, () => {
  const child = spawn("sleep", ["20"]);
  child.on("error", () => { failures += 1; });
  return child;
});
await new Promise((resolve) => setTimeout(resolve, 2000));
console.log("PROBE" + JSON.stringify({ disk, failures }) + "END");
children.forEach((child) => child.kill("SIGKILL"));
process.exit(1);
"""
    result = run_project(with_config(greedy))
    log = next(check["log"] for check in result["checks"] if check["name"] == "build")
    found = json.loads(log[log.index("PROBE") + 5 : log.index("END")])
    assert found["disk"] == "ENOSPC"
    assert found["failures"] > 0


@needs_sandbox
def test_unsafe_paths_are_refused() -> None:
    request = create_request()
    request["files"].append({"path": "../../tmp/escape.js", "content": "x"})
    with pytest.raises(SandboxError) as caught:
        run_project(request)
    assert caught.value.code == "sandbox_crashed"
