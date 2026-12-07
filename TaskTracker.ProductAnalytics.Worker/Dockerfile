ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG DOTNET_RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${DOTNET_SDK_IMAGE} AS build
WORKDIR /src
COPY . .
RUN dotnet restore TaskTracker.ProductAnalytics.Worker/TaskTracker.ProductAnalytics.Worker.csproj \
    && dotnet publish TaskTracker.ProductAnalytics.Worker/TaskTracker.ProductAnalytics.Worker.csproj -c Release -o /app/publish --no-restore

FROM ${DOTNET_RUNTIME_IMAGE} AS runtime
RUN if [ -f /etc/apt/sources.list.d/ubuntu.sources ]; then \
        sed -Ei 's#^(URIs:[[:blank:]]+)http://((archive|security|ports)\.ubuntu\.com/)#\1https://\2#' \
            /etc/apt/sources.list.d/ubuntu.sources; \
    fi \
    && apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15 \
        update --error-on=any \
    && apt-get -o Acquire::Retries=2 -o Acquire::http::Timeout=15 -o Acquire::https::Timeout=15 \
        install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
RUN useradd --create-home --shell /bin/sh appuser
COPY --from=build /app/publish .
USER appuser
ENTRYPOINT ["dotnet", "TaskTracker.ProductAnalytics.Worker.dll"]
