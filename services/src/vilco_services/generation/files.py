"""Reads template folders that ship with the package."""

from importlib.resources.abc import Traversable


def read_tree(directory: Traversable) -> dict[str, str]:
    found: dict[str, str] = {}

    def visit(folder: Traversable, prefix: str) -> None:
        for entry in folder.iterdir():
            if entry.is_dir():
                # Left behind when a developer builds the template itself.
                if entry.name not in ("bin", "obj", "node_modules"):
                    visit(entry, f"{prefix}{entry.name}/")
            else:
                found[prefix + entry.name] = entry.read_text(encoding="utf-8").replace("\r\n", "\n")

    visit(directory, "")
    return found
