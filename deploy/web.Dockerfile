# Build from the root of the repository: docker build -f deploy/web.Dockerfile .
FROM node:26-alpine AS build
WORKDIR /source
COPY apps/web/package.json apps/web/package-lock.json ./
RUN npm ci --ignore-scripts
COPY apps/web .
RUN npm run build

FROM caddy:2-alpine
RUN apk upgrade --no-cache
COPY deploy/Caddyfile /etc/caddy/Caddyfile
COPY --from=build /source/dist /srv
