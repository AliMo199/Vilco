"""
Fetches the npm packages that a lockfile names, so that a sandbox without network can check
existing code.

Nothing is run here. Packages come from the public npm registry only, and each must match its checksum.
"""

import base64
import hashlib
import json
import os
import tempfile
import uuid
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path
from typing import Any
from urllib.parse import unquote, urlsplit

import httpx

REGISTRY = "registry.npmjs.org"
MAX_PACKAGES = 3000
MAX_PACKAGE_BYTES = 120 * 1024 * 1024
MAX_TOTAL_BYTES = 700 * 1024 * 1024


class PackageError(Exception):
    """The message is safe to show."""


@dataclass(frozen=True)
class Package:
    # The path at the registry, which npm asks for again inside the sandbox.
    path: str
    sha512: bytes

    @property
    def cache_name(self) -> str:
        return hashlib.sha256(self.sha512).hexdigest()


def cache_directory() -> Path:
    return Path(os.environ.get("VILCO_PACKAGE_CACHE", "") or Path(tempfile.gettempdir()) / "vilco-packages")


def matches(allowed: Any, value: str) -> bool:
    """The os, cpu and libc fields: a list of names, where "!name" excludes one."""
    if not isinstance(allowed, list) or not allowed:
        return True
    names = [name for name in allowed if isinstance(name, str)]
    if f"!{value}" in names:
        return False
    wanted = [name for name in names if not name.startswith("!")]
    return not wanted or value in wanted


def read_lockfile(content: str, cpu: str = "x64") -> list[Package]:
    """Returns the packages for the Linux in the sandbox. Fails if one comes from somewhere else."""
    try:
        lock = json.loads(content)
        entries = lock["packages"].items()
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise PackageError(
            "package-lock.json needs format version 2 or 3. Run npm install with a current npm."
        ) from error
    packages: dict[str, Package] = {}
    for location, entry in entries:
        if not location or not isinstance(entry, dict) or entry.get("link") or entry.get("inBundle"):
            continue
        if "node_modules/" not in location:
            # A workspace, whose files are part of the project.
            continue
        if not (
            matches(entry.get("os"), "linux")
            and matches(entry.get("cpu"), cpu)
            and matches(entry.get("libc"), "glibc")
        ):
            continue
        name = location.rpartition("node_modules/")[2][:100]
        url = urlsplit(str(entry.get("resolved", "")))
        if (
            url.scheme != "https"
            or url.netloc != REGISTRY
            or not url.path.endswith(".tgz")
            or ".." in url.path
        ):
            raise PackageError(f"{name} does not come from the public npm registry.")
        digest = next(
            (part[7:] for part in str(entry.get("integrity", "")).split() if part.startswith("sha512-")), None
        )
        if digest is None:
            raise PackageError(f"{name} has no sha512 checksum in package-lock.json.")
        try:
            sha512 = base64.b64decode(digest, validate=True)
        except ValueError as error:
            raise PackageError(f"{name} has an invalid checksum in package-lock.json.") from error
        packages[url.path] = Package(url.path, sha512)
    if len(packages) > MAX_PACKAGES:
        raise PackageError(f"The project uses more than {MAX_PACKAGES} packages.")
    return list(packages.values())


def fetch(client: httpx.Client, package: Package, directory: Path) -> Path:
    target = directory / package.cache_name
    if target.is_file():
        return target
    name = unquote(package.path)[:100]
    digest = hashlib.sha512()
    temporary = directory / f"{package.cache_name}.{uuid.uuid4().hex}"
    size = 0
    try:
        with client.stream("GET", package.path) as response, temporary.open("wb") as output:
            if response.status_code != 200:
                raise PackageError(f"The npm registry does not have {name}.")
            for part in response.iter_bytes():
                size += len(part)
                if size > MAX_PACKAGE_BYTES:
                    raise PackageError(f"{name} is too large.")
                digest.update(part)
                output.write(part)
        if digest.digest() != package.sha512:
            raise PackageError(f"{name} does not match its checksum in package-lock.json.")
        temporary.replace(target)
    except httpx.HTTPError as error:
        raise PackageError("The npm registry could not be reached.") from error
    finally:
        temporary.unlink(missing_ok=True)
    return target


def fetch_all(
    packages: list[Package], transport: httpx.BaseTransport | None = None
) -> list[tuple[Package, Path]]:
    directory = cache_directory()
    directory.mkdir(parents=True, exist_ok=True)
    with (
        httpx.Client(base_url=f"https://{REGISTRY}", timeout=60, transport=transport) as client,
        ThreadPoolExecutor(16) as pool,
    ):
        paths = list(pool.map(lambda package: fetch(client, package, directory), packages))
    if sum(path.stat().st_size for path in paths) > MAX_TOTAL_BYTES:
        raise PackageError("The packages of this project are too large to check it here.")
    return list(zip(packages, paths, strict=True))
