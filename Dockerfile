# syntax=docker/dockerfile:1
# One Dockerfile, one target per app:
#   docker build --target api   -t mail-insights-api .
#   docker build --target evals -t mail-insights-evals .
#   docker build --target mcp   -t mail-insights-mcp .
#   docker build --target dashboard -t mail-insights-dashboard .
# Data, rules and reports are mounted at run time (see docker-compose.yml), never baked into an image.
# No Docker HEALTHCHECK: the runtime images have no curl, and health checks need confirmation (see CLAUDE.md).

ARG DOTNET_VERSION=10.0

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src

# Restore first, from project files only, so this layer is cached until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/MailInsights.Core/MailInsights.Core.csproj     src/MailInsights.Core/
COPY src/MailInsights.Agents/MailInsights.Agents.csproj src/MailInsights.Agents/
COPY src/MailInsights.Data/MailInsights.Data.csproj     src/MailInsights.Data/
COPY src/MailInsights.Mail/MailInsights.Mail.csproj     src/MailInsights.Mail/
COPY src/MailInsights.Mcp/MailInsights.Mcp.csproj       src/MailInsights.Mcp/
COPY src/MailInsights.Api/MailInsights.Api.csproj       src/MailInsights.Api/
COPY src/MailInsights.Evals/MailInsights.Evals.csproj   src/MailInsights.Evals/
RUN dotnet restore src/MailInsights.Api/MailInsights.Api.csproj \
 && dotnet restore src/MailInsights.Mcp/MailInsights.Mcp.csproj \
 && dotnet restore src/MailInsights.Evals/MailInsights.Evals.csproj

COPY src/ src/

FROM build AS publish-api
RUN dotnet publish src/MailInsights.Api/MailInsights.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM build AS publish-mcp
RUN dotnet publish src/MailInsights.Mcp/MailInsights.Mcp.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM build AS publish-evals
RUN dotnet publish src/MailInsights.Evals/MailInsights.Evals.csproj -c Release -o /app --no-restore /p:UseAppHost=false

# ---------- api: long-running web server ----------
# The SQLite database lives in /data, a named volume (see docker-compose.yml). The folder is created here and owned
# by the app user so a new named volume starts with the right owner.
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS api
WORKDIR /app
COPY --from=publish-api /app .
RUN mkdir -p /data && chown "$APP_UID" /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Database__Path=/data/mailinsights.db \
    Mail__DataPath=/mail/emails \
    App__ConfigFolder=/config
EXPOSE 8080
VOLUME ["/data"]
USER $APP_UID
ENTRYPOINT ["dotnet", "MailInsights.Api.dll"]

# ---------- mcp: read-only mail server over stdio (run with -i) ----------
FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION} AS mcp
WORKDIR /app
COPY --from=publish-mcp /app .
# The demo dataset; with Mcp__MailSource=Accounts it also reads the API's data volume, mounted read-only at /data.
ENV MAIL_DATA_PATH=/mail/emails \
    Database__Path=/data/mailinsights.db
USER $APP_UID
ENTRYPOINT ["dotnet", "MailInsights.Mcp.dll"]

# ---------- evals: run-once reports ----------
# Expects data/, config/ and evals/ mounted under /repo.
FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION} AS evals
WORKDIR /app
COPY --from=publish-evals /app .
ENV MAILINSIGHTS_ROOT=/repo
USER $APP_UID
ENTRYPOINT ["dotnet", "MailInsights.Evals.dll"]
CMD ["rules"]

# ---------- dashboard: React build served by nginx (non-root), proxying /api to the api service ----------
FROM node:22-alpine AS dashboard-build
WORKDIR /app
COPY dashboard/package.json dashboard/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY dashboard/ ./
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.27-alpine AS dashboard
COPY dashboard/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=dashboard-build /app/dist /usr/share/nginx/html
EXPOSE 8080
