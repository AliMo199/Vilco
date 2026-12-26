"""Every place where design text enters generated files goes through here."""

import html
import json
import re
import unicodedata


def ts_string(value: str) -> str:
    """A TypeScript string literal. Invisible and direction-changing characters are written as escapes."""
    literal = json.dumps(value, ensure_ascii=False)
    return "".join(
        character
        if unicodedata.category(character) not in ("Cc", "Cf", "Zl", "Zp", "Cs", "Co")
        else "".join(f"\\u{unit:04x}" for unit in utf16_units(character))
        for character in literal
    )


def utf16_units(character: str) -> list[int]:
    encoded = character.encode("utf-16-be", "surrogatepass")
    return [int.from_bytes(encoded[index : index + 2]) for index in range(0, len(encoded), 2)]


def jsx_text(value: str) -> str:
    return "{" + ts_string(value) + "}"


def one_line(value: str) -> str:
    """Also drops invisible characters, which can make text read differently from what it is."""
    visible = "".join(item for item in value if unicodedata.category(item) != "Cf")
    return " ".join(visible.split())


def html_text(value: str) -> str:
    return html.escape(one_line(value), quote=True)


def markdown_text(value: str) -> str:
    """One line of plain text, without links, HTML or formatting."""
    return re.sub(r"([\\`*_{}\[\]<>()#+!|~])", r"\\\1", one_line(value))


def pascal(label: str, fallback: str) -> str:
    plain = unicodedata.normalize("NFKD", label).encode("ascii", "ignore").decode()
    name = "".join(word[0].upper() + word[1:] for word in re.findall(r"[A-Za-z0-9]+", plain))[:50]
    return name if name[:1].isalpha() else fallback


def kebab(name: str) -> str:
    return re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "-", name).lower()


def unique(name: str, used: set[str]) -> str:
    candidate, number = name, 2
    while candidate.lower() in used:
        candidate, number = f"{name}{number}", number + 1
    used.add(candidate.lower())
    return candidate
