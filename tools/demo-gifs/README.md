# Demo GIF recording

Tooling for rendering the repo's VHS `*.tape` files into `demo.gif` artifacts for samples and
docs. **Native VHS/ttyd hangs on Windows** (it records fine on Linux — see
`.github/workflows/demo-gif.yml`), so on a Windows host we record inside a Linux container.

## Quick start

From the repo root, on a machine with Docker (Docker Desktop on Windows is fine):

```powershell
pwsh tools/demo-gifs/Record-Gif.ps1 -TapePath samples/organizations-exclusivity/demo.tape
```

That builds the image on first use, warm-builds the CLI, records the GIF to the path named by
the tape's `Output` directive, then extracts and opens the **last frame** so you can confirm the
recording shows the real terminal output. Useful switches: `-Rebuild` (force a fresh image),
`-WarmBuildProject ""` (skip the warm build), `-NoOpenFrame` (don't pop the viewer).

## Doing it by hand

If you'd rather not use the wrapper:

```bash
# from the repo root
docker build -f tools/demo-gifs/Dockerfile -t linkuity-vhs-record tools/demo-gifs

docker run --rm -v "$PWD:/repo" linkuity-vhs-record \
  "dotnet build src/Linkuity.Cli -c Debug -v quiet && vhs samples/organizations-exclusivity/demo.tape"

# ALWAYS verify the last frame (see the gotcha below):
docker run --rm -v "$PWD:/repo" linkuity-vhs-record \
  "ffmpeg -y -i samples/organizations-exclusivity/demo.gif -vf reverse -frames:v 1 /repo/lastframe.png"
```

On Windows PowerShell, replace `$PWD` with the repo path and add `MSYS_NO_PATHCONV=1` only if
you invoke docker through Git Bash.

## Why the image is built the way it is

- **Base `ghcr.io/charmbracelet/vhs`** already carries `vhs` + `ttyd` + `ffmpeg` + a headless
  chromium + libicu, which is far less fragile than assembling that toolchain onto a .NET base.
- **We add the .NET SDK** because the tapes drive `dotnet run` through the sample scripts.
- **We add a *real* standalone pwsh, not `dotnet tool install`.** The .NET-tool pwsh shim
  mis-forwards VHS's `-Login` launch as a bogus `dotnet-Login` subcommand, so the recorded
  session shows only an error and an empty prompt — while a direct `pwsh -File …` still works,
  so this passes every check **except the actual recording**.
- **Versions are pinned** (`VHS_IMAGE_TAG`, `PWSH_VERSION`, `DOTNET_CHANNEL` build args) so
  recordings are reproducible. Bump them deliberately, re-record, and read the last frame.
- **amd64 only** — the pwsh tarball is `linux-x64`.

## The one rule: read the last frame

A recording can be green on every automated check and still be useless — an empty prompt, a
half-finished run that overran the tape's `Sleep` window, a shell that errored. The GIF's *last
frame* is the only place that reveals it. The wrapper extracts and opens it automatically; if
you record by hand, run the `ffmpeg … -vf reverse -frames:v 1` command above and look.

## Writing a tape

- `Output` takes a **relative** path — an absolute `C:/…` path makes VHS read the drive colon
  as a command separator.
- Give the run a generous `Sleep` (the sample tapes use ~30s) and warm the build first, or the
  `dotnet run` inside the tape won't finish on camera.
- Match the existing tapes (`samples/**/demo.tape`, `showcases/**/demo.tape`) for shell/size
  conventions.
