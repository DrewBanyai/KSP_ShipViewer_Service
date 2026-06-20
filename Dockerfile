# syntax=docker/dockerfile:1

# ---- Stage 1: build & publish the .NET API ---------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore against just the project files first so layer caching survives source edits.
COPY KspShipViewer.slnx ./
COPY src/KspShipViewer.Core/KspShipViewer.Core.csproj src/KspShipViewer.Core/
COPY src/KspShipViewer.Api/KspShipViewer.Api.csproj src/KspShipViewer.Api/
RUN dotnet restore src/KspShipViewer.Api/KspShipViewer.Api.csproj

# The .csproj copies worker/**/*.py into the publish output, so bring the worker too.
COPY src/ src/
COPY worker/ worker/
RUN dotnet publish src/KspShipViewer.Api/KspShipViewer.Api.csproj -c Release -o /app /p:UseAppHost=false

# ---- Stage 2: runtime with Blender + python --------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# Blender to install. 4.2 LTS downloads reliably and supports Cycles (CPU) + EEVEE Next.
# Override to match your local Blender if you prefer (e.g. --build-arg BLENDER_SERIES=5.1
# --build-arg BLENDER_VERSION=5.1.0).
ARG BLENDER_SERIES=4.2
ARG BLENDER_VERSION=4.2.3

# python3 builds the catalog at startup; the rest are shared libs Blender loads even headless.
RUN apt-get update && apt-get install -y --no-install-recommends \
        python3 wget xz-utils ca-certificates \
        libx11-6 libxi6 libxxf86vm1 libxfixes3 libxrender1 libxext6 libsm6 \
        libxkbcommon0 libgl1 libglu1-mesa libegl1 libgomp1 \
    && rm -rf /var/lib/apt/lists/*

# Download and extract Blender to /opt/blender.
RUN wget -q "https://download.blender.org/release/Blender${BLENDER_SERIES}/blender-${BLENDER_VERSION}-linux-x64.tar.xz" -O /tmp/blender.tar.xz \
    && mkdir -p /opt/blender \
    && tar -xJf /tmp/blender.tar.xz -C /opt/blender --strip-components=1 \
    && rm /tmp/blender.tar.xz \
    && ln -s /opt/blender/blender /usr/local/bin/blender

WORKDIR /app
COPY --from=build /app ./
COPY docker/entrypoint.sh /usr/local/bin/entrypoint.sh
RUN chmod +x /usr/local/bin/entrypoint.sh

# Render engine + worker/catalog locations. Mounts are described in docker-compose.yml.
ENV ASPNETCORE_URLS=http://+:8080 \
    KSPSV_RENDER_ENGINE=CYCLES \
    KSPSV_CYCLES_SAMPLES=48 \
    Blender__ExecutablePath=/opt/blender/blender \
    Blender__Mode=Pool \
    Blender__PoolSize=1 \
    Blender__WorkerScriptPath=/app/worker/worker_server.py \
    Blender__RenderScriptPath=/app/worker/render_vessel.py \
    Blender__MuReaderPath=/mu \
    Blender__CatalogPath=/data/catalog.json \
    GAMEDATA_PATH=/assets/GameData \
    KSPSV_LOD_DIR=/data/lod

EXPOSE 8080
ENTRYPOINT ["/usr/local/bin/entrypoint.sh"]
