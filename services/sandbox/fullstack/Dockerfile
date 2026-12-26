# .NET, SQL Server, Node.js and a browser in one image, so that a complete application can be tested without any network.
# SQL Server runs as the free Express edition and only for the length of one test run.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS dotnet
FROM node:26-slim AS node

FROM mcr.microsoft.com/mssql/server:2025-latest
USER root
ENV PLAYWRIGHT_BROWSERS_PATH=/opt/browsers DOTNET_ROOT=/usr/share/dotnet \
  PATH=/usr/share/dotnet:/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
COPY --from=dotnet /usr/share/dotnet /usr/share/dotnet
COPY --from=node /usr/local/bin /usr/local/bin
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules

WORKDIR /opt/app
COPY src/vilco_services/generation/templates/react/package.json src/vilco_services/generation/templates/react/package-lock.json ./
RUN npm ci --ignore-scripts --no-audit --no-fund

WORKDIR /opt/runner
COPY sandbox/runner/package.json sandbox/runner/package-lock.json ./
# SQL Server asks for the right to use low ports. It does not need it, and the sandbox refuses it.
RUN npm ci --ignore-scripts --no-audit --no-fund \
  && node node_modules/playwright/cli.js install --with-deps --only-shell chromium \
  && apt-get install -y --no-install-recommends fonts-inter libcap2-bin libicu74 \
  && setcap -r /opt/mssql/bin/sqlservr \
  && rm -rf /var/lib/apt/lists/* /root/.npm

# The exact packages of the lockfiles, in a folder that stays read-only.
COPY src/vilco_services/generation/templates/aspnetcore /opt/seed
RUN cd /opt/seed && NUGET_PACKAGES=/opt/nuget dotnet restore App.slnx --locked-mode \
  && dotnet tool install dotnet-ef --version 11.0.1 --tool-path /opt/tools \
  && rm -rf /opt/seed /root/.dotnet /tmp/* && chmod -R a+rX /opt/nuget /opt/tools

COPY sandbox/runner/common.mjs sandbox/runner/fullstack.mjs ./
RUN useradd --uid 10002 --no-create-home --shell /usr/sbin/nologin sandbox
USER 10002
WORKDIR /work
ENTRYPOINT ["node", "/opt/runner/fullstack.mjs"]
