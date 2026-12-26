# Everything a generated React project may use, installed ahead of time from lockfiles.
# Containers started from this image have no network, so nothing can be added later.
FROM node:26-slim
ENV PLAYWRIGHT_BROWSERS_PATH=/opt/browsers

WORKDIR /opt/app
COPY src/vilco_services/generation/templates/react/package.json src/vilco_services/generation/templates/react/package-lock.json ./
RUN npm ci --ignore-scripts --no-audit --no-fund

WORKDIR /opt/runner
COPY sandbox/runner/package.json sandbox/runner/package-lock.json ./
RUN npm ci --ignore-scripts --no-audit --no-fund \
  && node node_modules/playwright/cli.js install --with-deps --only-shell chromium \
  && apt-get install -y --no-install-recommends fonts-inter \
  && rm -rf /var/lib/apt/lists/* /root/.npm

COPY sandbox/runner/common.mjs sandbox/runner/react.mjs sandbox/runner/code.mjs ./
RUN useradd --uid 10002 --no-create-home --shell /usr/sbin/nologin sandbox
USER 10002
WORKDIR /work
ENTRYPOINT ["node", "/opt/runner/react.mjs"]
