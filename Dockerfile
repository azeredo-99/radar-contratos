# Images for the API, the worker and the web app (with Caddy in front).
#   docker build --target api    -t radar-api .
#   docker build --target worker -t radar-worker .
#   docker build --target web    -t radar-web .
# deploy/compose.yml builds all three.

# ---- .NET build: one restore and publish for the API and the worker ----
FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS dotnet-build
WORKDIR /src
COPY global.json Radar.slnx ./
COPY shared/ shared/
COPY src/ src/
RUN dotnet publish src/Radar.Api/Radar.Api.csproj -c Release -o /out/api \
 && dotnet publish src/Radar.Worker/Radar.Worker.csproj -c Release -o /out/worker

# ---- API ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=dotnet-build /out/api ./
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0
# The images' non-root user.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Radar.Api.dll"]

# ---- Worker: the weekly schedule, or one command (migrate, ingest, index, ...) ----
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS worker
WORKDIR /app
COPY --from=dotnet-build /out/worker ./
ENV DOTNET_ENVIRONMENT=Production \
    Ingestion__DownloadDirectory=/data/downloads
# A named volume mounted here starts with this owner, so the non-root user can write the downloads.
RUN mkdir -p /data/downloads && chown -R $APP_UID /data
USER $APP_UID
ENTRYPOINT ["dotnet", "Radar.Worker.dll"]

# ---- Web app: static files built with Vite ----
FROM node:22-alpine AS web-build
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY shared/ /src/shared/
COPY web/ ./
RUN npm run build

# ---- Caddy: HTTPS, the web app, and /api forwarded to the API ----
FROM caddy:2-alpine AS web
COPY --from=web-build /src/web/dist /srv
COPY deploy/Caddyfile /etc/caddy/Caddyfile
