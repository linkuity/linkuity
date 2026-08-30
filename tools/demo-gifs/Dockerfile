# Recording image for VHS demo GIFs, used on Windows hosts where native VHS/ttyd hangs.
# See ./README.md for usage and knowledge/constraints/recording-demo-gifs for when you need it.
#
# The base carries vhs + ttyd + ffmpeg + a headless chromium + libicu (Debian). We add the
# .NET SDK (the tapes drive `dotnet run`) and a REAL standalone pwsh — the `dotnet tool`
# pwsh shim mis-forwards VHS's `-Login` launch and records only an empty/error prompt, which
# passes every check except the actual recording.
#
# amd64 only: the pwsh tarball URL is linux-x64. Build/run on an x86-64 host (Docker Desktop
# on Windows qualifies).
#
# Versions are pinned for reproducible recordings; bump deliberately, then re-record and read
# the GIF's last frame to confirm.
ARG VHS_IMAGE_TAG=v0.11.0
FROM ghcr.io/charmbracelet/vhs:${VHS_IMAGE_TAG}

ARG DOTNET_CHANNEL=10.0
ARG PWSH_VERSION=7.4.6

RUN apt-get update \
 && apt-get install -y --no-install-recommends curl ca-certificates libicu-dev bash \
 && rm -rf /var/lib/apt/lists/*

# .NET SDK (channel, so it tracks the latest patch of the pinned major/minor)
RUN curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh \
 && chmod +x /tmp/dotnet-install.sh \
 && /tmp/dotnet-install.sh --channel "${DOTNET_CHANNEL}" --install-dir /usr/share/dotnet \
 && rm /tmp/dotnet-install.sh \
 && ln -s /usr/share/dotnet/dotnet /usr/local/bin/dotnet
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 \
    PATH="/usr/share/dotnet:${PATH}"

# Real standalone PowerShell (NOT `dotnet tool install`)
RUN curl -fsSL "https://github.com/PowerShell/PowerShell/releases/download/v${PWSH_VERSION}/powershell-${PWSH_VERSION}-linux-x64.tar.gz" -o /tmp/pwsh.tgz \
 && mkdir -p /opt/microsoft/powershell/7 \
 && tar -xzf /tmp/pwsh.tgz -C /opt/microsoft/powershell/7 \
 && rm /tmp/pwsh.tgz \
 && chmod +x /opt/microsoft/powershell/7/pwsh \
 && ln -s /opt/microsoft/powershell/7/pwsh /usr/local/bin/pwsh

WORKDIR /repo
ENTRYPOINT ["/bin/bash", "-lc"]
