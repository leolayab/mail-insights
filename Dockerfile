# syntax=docker/dockerfile:1
# One Dockerfile, one target per app:
#   docker build --target api   -t mail-insights-api .
#   docker build --target evals -t mail-insights-evals .
#   docker build --target mcp   -t mail-insights-mcp .
# Data, rules and reports are mounted at run time (see docker-compose.yml), never baked into an image.
# No HEALTHCHECK yet: the runtime images have no curl. Revisit in Phase 5 (needs confirmation, see CLAUDE.md).

ARG DOTNET_VERSION=10.0

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src

# Restore first, from project files only, so this layer is cached until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/MailInsights.Core/MailInsights.Core.csproj     src/MailInsights.Core/
COPY src/MailInsights.Agents/MailInsights.Agents.csproj src/MailInsights.Agents/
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
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS api
WORKDIR /app
COPY --from=publish-api /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "MailInsights.Api.dll"]

# ---------- mcp: read-only mail server over stdio (run with -i) ----------
FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION} AS mcp
WORKDIR /app
COPY --from=publish-mcp /app .
ENV MAIL_DATA_PATH=/data/emails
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
