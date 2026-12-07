ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG DOTNET_RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${DOTNET_SDK_IMAGE} AS build

WORKDIR /src

COPY TaskTracker.API/TaskTracker.API.csproj TaskTracker.API/
COPY TaskTracker.Bussiness/TaskTracker.Bussiness.csproj TaskTracker.Bussiness/
COPY TaskTracker.Core/TaskTracker.Core.csproj TaskTracker.Core/
COPY TaskTracker.DataAccess/TaskTracker.DataAccess.csproj TaskTracker.DataAccess/
COPY TaskTracker.Entities/TaskTracker.Entities.csproj TaskTracker.Entities/

RUN dotnet restore TaskTracker.API/TaskTracker.API.csproj

COPY TaskTracker.API/ TaskTracker.API/
COPY TaskTracker.Bussiness/ TaskTracker.Bussiness/
COPY TaskTracker.Core/ TaskTracker.Core/
COPY TaskTracker.DataAccess/ TaskTracker.DataAccess/
COPY TaskTracker.Entities/ TaskTracker.Entities/

RUN dotnet publish TaskTracker.API/TaskTracker.API.csproj \
    -c Release \
    --no-restore \
    -o /app/publish


FROM build AS migration-build

RUN dotnet tool install --global dotnet-ef --version 10.0.8

ENV PATH="/root/.dotnet/tools:${PATH}"

RUN dotnet ef migrations bundle \
        --project TaskTracker.Core/TaskTracker.Core.csproj \
        --startup-project TaskTracker.API/TaskTracker.API.csproj \
        --context TaskTrackerDbContext \
        --self-contained \
        --target-runtime linux-x64 \
        --output /app/efbundle

FROM ${DOTNET_RUNTIME_IMAGE} AS runtime-base

# Use HTTPS for the official Ubuntu Deb822 sources while preserving suites and signing keys.
RUN if [ -f /etc/apt/sources.list.d/ubuntu.sources ]; then \
        sed -Ei 's#^(URIs:[[:blank:]]+)http://((archive|security|ports)\.ubuntu\.com/)#\1https://\2#' \
            /etc/apt/sources.list.d/ubuntu.sources; \
    fi

FROM runtime-base AS migrations

RUN apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15 \
        update --error-on=any \
    && apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15 \
        install -y --no-install-recommends libgssapi-krb5-2 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app

COPY --from=migration-build /app/efbundle ./efbundle

ENV DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp/tasktracker-bundle
USER $APP_UID

ENTRYPOINT ["./efbundle"]

FROM build AS worker-build
COPY TaskTracker.Messaging/ TaskTracker.Messaging/
COPY TaskTracker.Messaging.Worker/ TaskTracker.Messaging.Worker/
COPY TaskTracker.Analytics.Worker/ TaskTracker.Analytics.Worker/
RUN dotnet publish TaskTracker.Messaging.Worker/TaskTracker.Messaging.Worker.csproj -c Release -o /app/messaging \
    && dotnet publish TaskTracker.Analytics.Worker/TaskTracker.Analytics.Worker.csproj -c Release -o /app/analytics

FROM runtime-base AS http-runtime

RUN apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15 \
        update --error-on=any \
    && apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15 \
        install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
USER $APP_UID

FROM http-runtime AS messaging
COPY --from=worker-build /app/messaging .
ENTRYPOINT ["dotnet", "TaskTracker.Messaging.Worker.dll"]

FROM http-runtime AS analytics
COPY --from=worker-build /app/analytics .
ENTRYPOINT ["dotnet", "TaskTracker.Analytics.Worker.dll"]

FROM http-runtime AS runtime
USER root
COPY --from=build /app/publish .
RUN install -d -m 0700 -o "$APP_UID" /app/App_Data/task-files

ENV ASPNETCORE_HTTP_PORTS=8080

EXPOSE 8080

USER $APP_UID

ENTRYPOINT ["dotnet", "TaskTracker.API.dll"]
