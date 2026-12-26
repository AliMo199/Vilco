"""Builds the sandbox image when it is missing. Run: python -m vilco_services.execution.image"""

import subprocess
import sys

from .sandbox import SERVICES, docker, image_reference


def main() -> int:
    image = image_reference()
    if docker("image", "inspect", image).returncode == 0:
        print(f"{image} is ready.")
        return 0
    command = ["docker", "build", "--file", "sandbox/react/Dockerfile", "--tag", image, "."]
    return subprocess.run(command, cwd=SERVICES, check=False).returncode  # noqa: S603


if __name__ == "__main__":
    sys.exit(main())
