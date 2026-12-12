# syntax=docker/dockerfile:1
# Build context: repository root. docker build -f docker/web.Dockerfile .
# The web client, served by nginx with its security headers, and the way to the API from the same origin (ADR 0021).

FROM node:22-alpine AS build
WORKDIR /src/web
# A bounded heap for the Angular build, as on small build machines.
ENV NODE_OPTIONS=--max-old-space-size=1200

# Install first (cached until the lock file changes). No browsers: they are for tests only.
COPY web/package.json web/package-lock.json ./
RUN PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD=1 npm ci --no-audit --no-fund

COPY web/ ./
RUN npm run build

# Runs as an unprivileged user and listens on 8080.
FROM nginxinc/nginx-unprivileged:1.31-alpine AS final
COPY docker/nginx/security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY docker/nginx/web.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /src/web/dist/pingra-web/browser /usr/share/nginx/html
ENV PINGRA_API_UPSTREAM=http://api:8080
EXPOSE 8080
