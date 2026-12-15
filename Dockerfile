# syntax=docker/dockerfile:1
#
# One container: the SPA, the API, the Discord bot and the sync scheduler (spec 2.5). The build
# context is the repository root, because the image needs both the .NET solution and the Vite
# project and they are siblings under src/.

# ─────────────────────────────────────────────────────────────────────────────
# Stage 1 — the SPA. Vite writes it straight into Modbot.Server/wwwroot (see
# src/Modbot.Web/vite.config.ts), which the publish stage then picks up as static web assets.
# ─────────────────────────────────────────────────────────────────────────────
FROM node:24-alpine AS web
WORKDIR /src

# Lockfile first: dependencies change far less often than source, and this layer is the slow one.
COPY src/Modbot.Web/package.json src/Modbot.Web/package-lock.json src/Modbot.Web/
RUN cd src/Modbot.Web && npm ci

COPY src/Modbot.Web/ src/Modbot.Web/
RUN cd src/Modbot.Web && npm run build

# ─────────────────────────────────────────────────────────────────────────────
# Stage 2 — publish. Project files first so a source-only change does not re-resolve NuGet.
# ─────────────────────────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props global.json ./
COPY src/Modbot.Shared/Modbot.Shared.csproj src/Modbot.Shared/
COPY src/Modbot.Core/Modbot.Core.csproj src/Modbot.Core/
COPY src/Modbot.VRChat/Modbot.VRChat.csproj src/Modbot.VRChat/
COPY src/Modbot.Analytics/Modbot.Analytics.csproj src/Modbot.Analytics/
COPY src/Modbot.Evidence/Modbot.Evidence.csproj src/Modbot.Evidence/
COPY src/Modbot.Backups/Modbot.Backups.csproj src/Modbot.Backups/
COPY src/Modbot.Discord/Modbot.Discord.csproj src/Modbot.Discord/
COPY src/Modbot.Moderation/Modbot.Moderation.csproj src/Modbot.Moderation/
COPY src/Modbot.AI/Modbot.AI.csproj src/Modbot.AI/
COPY src/Modbot.Demo/Modbot.Demo.csproj src/Modbot.Demo/
COPY src/Modbot.Api/Modbot.Api.csproj src/Modbot.Api/
COPY src/Modbot.Server/Modbot.Server.csproj src/Modbot.Server/

# The publish below compiles Modbot's own assemblies to machine code ahead of time (ReadyToRun),
# which needs to know the machine it is for. Docker already knows: TARGETARCH is the architecture
# being built, and it is the architecture of the runner in the host image workflow, which builds
# amd64 and arm64 on their own native machines. The restore has to be told the same thing, because
# the tool that does the compiling arrives as a package and is only restored when the restore knows
# it is wanted.
#
# Docker and .NET call the architectures different things, so the three the runtime image below is
# published for are mapped across by hand -- 32-bit Arm included, so a build on 32-bit Raspberry Pi
# OS still works. Anything else stops the build here, with a sentence, rather than failing further
# down with something harder to read.
ARG TARGETARCH
RUN case "$TARGETARCH" in \
        amd64) echo linux-x64 > /tmp/architecture ;; \
        arm64) echo linux-arm64 > /tmp/architecture ;; \
        arm) echo linux-arm > /tmp/architecture ;; \
        *) echo "Modbot has no .NET name for the architecture '$TARGETARCH'." >&2; exit 1 ;; \
    esac \
 && dotnet restore src/Modbot.Server/Modbot.Server.csproj \
        --runtime "$(cat /tmp/architecture)" \
        -p:PublishReadyToRun=true

COPY src/ src/
COPY --from=web /src/src/Modbot.Server/wwwroot/ src/Modbot.Server/wwwroot/

# The commit and branch shown on the Deployment card. .git is not in the build context, so the build
# cannot ask git; Railway supplies these to a Dockerfile that declares them, and anyone else can pass
# them with --build-arg. They reach MSBuild as environment variables (see Modbot.Server.csproj).
# Declared here, after the restore and the source copy, so a new commit does not throw away those
# layers. Unset is fine: the running container falls back to the same variables at runtime.
ARG RAILWAY_GIT_COMMIT_SHA
ARG RAILWAY_GIT_BRANCH

# The release version, YYYY.M.PATCH, for a build that is one. The host image workflow passes it
# from a host-v tag; anything else leaves it unset and the build carries the development version.
# Passed as a property rather than read from the environment, because Directory.Build.props keys
# the version stamping on the ModbotRelease property and an empty one must mean "not a release".
ARG MODBOT_RELEASE

# ReadyToRun, since 2026-09-24. Without it every one of Modbot's fifty-odd assemblies is compiled
# to machine code the first time each method runs, and the compiler's own working memory is part of
# what the server is holding while it starts. With it that work is done here instead, once, and the
# result is read straight off disk -- which is memory the kernel can throw away again, where a
# compiled method never was. Measured on the same machine, four cores, the same database: a first
# start that applies every migration went from 4.86 s and a high point of 223 MiB to 3.01 s and
# 180 MiB, a later start from 1.98 s to 1.53 s, and the settled idle from 161 MiB to 144 MiB.
#
# It costs 82 MB of image, and it is worth it everywhere, not only on a small machine: the image is
# downloaded once and the memory is held for as long as the server runs. A Raspberry Pi is simply
# where it shows most, because its four cores are slow and the compiling is what they would be
# doing.
#
# The framework itself is already compiled this way in the runtime image below, so what is added
# here is Modbot's own code and the packages it uses.
RUN dotnet publish src/Modbot.Server/Modbot.Server.csproj \
        --configuration Release \
        --no-restore \
        --runtime "$(cat /tmp/architecture)" \
        --self-contained false \
        -p:PublishReadyToRun=true \
        --output /app \
        ${MODBOT_RELEASE:+-p:ModbotRelease=$MODBOT_RELEASE}

# ─────────────────────────────────────────────────────────────────────────────
# Stage 3 — runtime.
# ─────────────────────────────────────────────────────────────────────────────
# Debian rather than Alpine, since 2026-09-18. The deployed server segfaulted repeatedly under a
# page that opens tens of connections at once -- signal 11, no managed exception, nothing for the
# crash guard to catch, and one captured stack inside the socket engine's own type initialiser.
# The same image survived far heavier load locally, memory was never above a sixteenth of the
# limit, and no managed code in this image calls into anything native. What was left was the C
# library underneath, and musl is where .NET is least exercised. Debian is the supported ground.
# If this is ever revisited, the evidence is in .agent/research/2026-09-18-file-proxy-crash.md and
# 2026-09-18-live-socket-crash.md.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Npgsql probes for GSSAPI at startup; without the library the loader prints "Cannot load library
# libgssapi_krb5.so.2" to stderr before Serilog is even involved -- harmless, unsuppressable, and
# the first thing an operator sees in the dashboard on every boot. curl drives the HEALTHCHECK
# below, which busybox wget did on Alpine; Debian's image carries neither.
RUN apt-get update     && apt-get install -y --no-install-recommends libgssapi-krb5-2 curl     && rm -rf /var/lib/apt/lists/*

# Scheduled backups (plan 2026-12-05-scheduled-backups): pg_dump and pg_restore make and check the
# backup, age locks it with the recovery key. PostgreSQL is always a separate service, so the
# backup is made from here, over the same connection Modbot already uses.
#
# The PostgreSQL client comes from the PostgreSQL project's own apt repository at one major
# version, because pg_dump must be the same major version as the server or newer, and the
# distribution's own client is whatever the release carried. The newest major is pinned: a newer
# client dumps an older server, an older one refuses. Modbot checks the two versions before every
# backup and says so on Health when the server is the newer one, so moving this number is a
# rebuild, not a code change. The repository's signing key is checked against its known checksum.
#
# The PostgreSQL repository has no 32-bit Arm build; there the distribution's client is used and
# the same check decides whether it is new enough.
#
# age is in the distribution's own repository (Ubuntu 24.04, universe).
ARG POSTGRES_CLIENT_MAJOR=18
ARG PGDG_SIGNER_SHA256=0144068502a1eddd2a0280ede10ef607d1ec592ce819940991203941564e8e76
RUN set -e; \
    apt-get update; \
    if [ "$(dpkg --print-architecture)" = "armhf" ]; then \
        client=postgresql-client; \
    else \
        . /etc/os-release; \
        install -d /usr/share/postgresql-common/pgdg; \
        curl -fsSL -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc \
            https://www.postgresql.org/media/keys/ACCC4CF8.asc; \
        echo "${PGDG_SIGNER_SHA256}  /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc" | sha256sum -c -; \
        echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt ${VERSION_CODENAME}-pgdg main" \
            > /etc/apt/sources.list.d/pgdg.list; \
        apt-get update; \
        client="postgresql-client-${POSTGRES_CLIENT_MAJOR}"; \
    fi; \
    apt-get install -y --no-install-recommends "$client" age; \
    rm -rf /var/lib/apt/lists/*

# The base image sets ASPNETCORE_HTTP_PORTS=8080, which Modbot then overrides from PORT -- and
# Kestrel warns about the override on every start. Cleared so the warning does not appear; PORT
# remains the only thing that decides the port.
ENV ASPNETCORE_HTTP_PORTS=

COPY --from=build /app/ ./

# Serilog writes six streams into ./logs relative to the content root, and evidence stored on disk
# goes under ./data. Backups go to ./data/backups by default, and are made in ./data/backup-work
# before they are locked and moved into place.
RUN mkdir -p /app/logs /app/data/evidence /app/data/dumps /app/data/backups /app/data/backup-work

# Runs as root, deliberately, since 2026-09-18. A mounted volume arrives owned by root whatever the
# image did at build time -- the mount replaces the directory and its ownership with it -- so an
# unprivileged user could not write into one. On Railway that showed up as crash dumps being
# switched on and the folder for them failing to be made, and it would have hit evidence on disk
# the same way.
#
# So the container starts as root and steps down in the entry point below, once the volume is
# actually there to be fixed. Modbot itself never runs as root; only the two lines that take
# ownership of the writable folders do.
USER root

# Documentation only -- the real port comes from PORT at runtime. It is deliberately not an ENV
# line: the value belongs to the host that starts the container, is unset while the image is being
# built, and baking a default here would make an image that ignores the platform's assignment.
EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl --fail --silent --output /dev/null "http://127.0.0.1:${PORT:-8080}/health/live" || exit 1

# Shell form so ${PORT} is resolved when the container starts. The default matches
# ModbotEnvironment's, and exec keeps dotnet as PID 1 so SIGTERM reaches it and shutdown is clean.
#
# The two folders Modbot writes to are taken over first, because a volume mounted on either arrives
# owned by root and the image's own build-time ownership went with the directory it replaced. Then
# setpriv drops to the unprivileged user the base image provides, so the server itself never runs
# as root -- the privilege exists only long enough to make the volume usable. A chown that fails is
# not fatal: a deployment with no volume has nothing to fix and should still start.
#
# The two backup folders are then taken back to the owner alone: the group-writable rule above is
# for logs and evidence, and a backup (locked or, in the work folder, not yet) is for Modbot only.
ENTRYPOINT ["/bin/sh", "-c", "export PORT=\"${PORT:-8080}\"; chown -R \"${APP_UID}\":0 /app/logs /app/data 2>/dev/null || true; chmod -R g+rwX /app/logs /app/data 2>/dev/null || true; chmod -R go= /app/data/backups /app/data/backup-work 2>/dev/null || true; exec setpriv --reuid=\"${APP_UID}\" --regid=0 --clear-groups dotnet /app/Modbot.Server.dll"]
