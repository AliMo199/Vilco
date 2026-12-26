# One image for both services. compose.yaml chooses the command.
FROM python:3.13-slim AS build
WORKDIR /app
RUN pip install --no-cache-dir uv==0.11.0
ENV UV_COMPILE_BYTECODE=1 UV_LINK_MODE=copy
COPY pyproject.toml uv.lock ./
RUN uv sync --frozen --no-dev --no-install-project
COPY src ./src
RUN uv sync --frozen --no-dev --no-editable

FROM python:3.13-slim
# Nothing is installed at run time, and pip brings old copies of other packages.
RUN apt-get update && apt-get upgrade -y && rm -rf /var/lib/apt/lists/* && python -m pip uninstall --yes --root-user-action=ignore pip
RUN useradd --uid 10001 --no-create-home --shell /usr/sbin/nologin vilco
COPY --from=build /app/.venv /app/.venv
ENV PATH=/app/.venv/bin:$PATH PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1
USER 10001
EXPOSE 8000
