"""Decodes untrusted images once and re-encodes them, dropping metadata and anything hidden in the file."""

import base64
import io
import warnings

from PIL import Image, ImageOps, UnidentifiedImageError

from ..contracts import NormalizedImage

MAX_SIDE = 12_000
MAX_PIXELS = 50_000_000
THUMBNAIL_SIDE = 640


class UndecodableImageError(Exception):
    pass


def decode(content: bytes) -> Image.Image:
    try:
        with warnings.catch_warnings():
            warnings.simplefilter("error", Image.DecompressionBombWarning)
            with Image.open(io.BytesIO(content), formats=["PNG", "JPEG", "WEBP"]) as source:
                # The header size is known before any pixels are decoded.
                if max(source.size) > MAX_SIDE or source.width * source.height > MAX_PIXELS:
                    raise UndecodableImageError("The image is too large.")
                source.load()
                upright = ImageOps.exif_transpose(source).convert("RGBA")
    except (
        UnidentifiedImageError,
        Image.DecompressionBombError,
        Image.DecompressionBombWarning,
        OSError,
        SyntaxError,
        ValueError,
    ) as error:
        raise UndecodableImageError("The image could not be decoded.") from error

    # Transparent designs are normally shown on white.
    canvas = Image.new("RGBA", upright.size, "white")
    return Image.alpha_composite(canvas, upright).convert("RGB")


def encode(image: Image.Image, format_name: str, **options: int) -> str:
    buffer = io.BytesIO()
    image.save(buffer, format_name, **options)
    return base64.b64encode(buffer.getvalue()).decode("ascii")


def normalize(content: bytes) -> NormalizedImage:
    image = decode(content)
    thumbnail = image.copy()
    thumbnail.thumbnail((THUMBNAIL_SIDE, THUMBNAIL_SIDE * 2), Image.Resampling.LANCZOS)
    return NormalizedImage(
        width=image.width,
        height=image.height,
        normalized_png=encode(image, "PNG", compress_level=6),
        thumbnail_webp=encode(thumbnail, "WEBP", quality=82),
    )
