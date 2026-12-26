"""Builds the sandbox images that are missing. Run: python -m vilco_services.execution.image"""

import subprocess
import sys

from .sandbox import FULLSTACK, REACT, SERVICES, Profile, docker, image_reference


def remove_outdated(profile: Profile, current: str) -> None:
    """Old versions are never used again, and each takes gigabytes. Images in use are left alone."""
    listed = docker("image", "ls", profile.image, "--format={{.Repository}}:{{.Tag}}")
    for name in listed.stdout.split():
        if name != current and docker("image", "rm", name).returncode == 0:
            print(f"Removed outdated {name}.")


def main() -> int:
    for profile in (REACT, FULLSTACK):
        image = image_reference(profile)
        if docker("image", "inspect", image).returncode == 0:
            print(f"{image} is ready.")
            remove_outdated(profile, image)
            continue
        command = ["docker", "build", "--file", profile.dockerfile, "--tag", image, "."]
        code = subprocess.run(command, cwd=SERVICES, check=False).returncode  # noqa: S603
        if code != 0:
            return code
        remove_outdated(profile, image)
    return 0


if __name__ == "__main__":
    sys.exit(main())
