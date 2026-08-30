<#
.SYNOPSIS
    Record a VHS demo GIF inside Docker (native VHS/ttyd hangs on Windows).

.DESCRIPTION
    Builds the recording image (tools/demo-gifs/Dockerfile) if it is missing, then runs the
    given .tape inside a container with the repo bind-mounted at /repo. Warm-builds the CLI
    first so the `dotnet run` inside the tape finishes within the tape's Sleep window, then
    extracts the GIF's LAST FRAME and opens it — a bad shell inside the container passes every
    other check but records only an empty prompt, and the last frame is the only place that
    shows. See ./README.md and knowledge/constraints/recording-demo-gifs.

.PARAMETER TapePath
    Path to the .tape file, relative to the repo root or absolute.

.PARAMETER WarmBuildProject
    Project to warm-build before recording. Defaults to src/Linkuity.Cli. Use "" to skip.

.PARAMETER Rebuild
    Force `docker build` even if the image already exists.

.PARAMETER NoOpenFrame
    Extract the last frame but do not open it in a viewer (still prints its path).

.EXAMPLE
    pwsh tools/demo-gifs/Record-Gif.ps1 -TapePath samples/organizations-exclusivity/demo.tape
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$TapePath,
    [string]$WarmBuildProject = "src/Linkuity.Cli",
    [string]$ImageName = "linkuity-vhs-record",
    [switch]$Rebuild,
    [switch]$NoOpenFrame
)

$ErrorActionPreference = "Stop"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw "docker not found on PATH. This recorder runs VHS inside Docker (native VHS/ttyd hangs on Windows)."
}

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\..")).Path
$dockerDir = $PSScriptRoot

# Resolve the tape and reduce it to a repo-relative, forward-slashed path for use inside /repo.
$tapeFull = (Resolve-Path -LiteralPath $TapePath).Path
if (-not $tapeFull.StartsWith($repoRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Tape '$tapeFull' is not inside the repo ($repoRoot); it must be mounted at /repo to record."
}
$tapeRel = $tapeFull.Substring($repoRoot.Length).TrimStart('\','/').Replace('\','/')

# The tape's `Output` directive tells us which GIF to verify afterwards.
$outputLine = Get-Content -LiteralPath $tapeFull | Where-Object { $_ -match '^\s*Output\s+(.+?)\s*$' } | Select-Object -First 1
if (-not $outputLine) { throw "Tape '$tapeRel' has no `Output` directive." }
$gifRel = ($outputLine -replace '^\s*Output\s+', '').Trim().Replace('\','/')

# 1) Build the image if needed.
$exists = (& docker image inspect $ImageName 2>$null); $imagePresent = $LASTEXITCODE -eq 0
if ($Rebuild -or -not $imagePresent) {
    Write-Host "Building $ImageName from tools/demo-gifs/Dockerfile ..." -ForegroundColor Cyan
    & docker build -f (Join-Path $dockerDir "Dockerfile") -t $ImageName $dockerDir
    if ($LASTEXITCODE -ne 0) { throw "docker build failed." }
}

# 2) Warm-build (optional) + record, with the repo mounted at /repo.
$record = if ([string]::IsNullOrWhiteSpace($WarmBuildProject)) {
    "vhs '$tapeRel'"
} else {
    "dotnet build '$WarmBuildProject' -c Debug -v quiet && vhs '$tapeRel'"
}
Write-Host "Recording $tapeRel -> $gifRel ..." -ForegroundColor Cyan
& docker run --rm -v "${repoRoot}:/repo" $ImageName "set -e; $record"
if ($LASTEXITCODE -ne 0) { throw "Recording failed." }

$gifFull = Join-Path $repoRoot ($gifRel -replace '/','\')
if (-not (Test-Path -LiteralPath $gifFull)) { throw "vhs finished but produced no GIF at $gifRel." }
Write-Host "GIF written: $gifFull ($([math]::Round((Get-Item $gifFull).Length/1KB)) KB)" -ForegroundColor Green

# 3) Extract the last frame (inside the image, so no host ffmpeg needed) and open it.
$frameDir = Join-Path ([System.IO.Path]::GetTempPath()) ("vhs-lastframe-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $frameDir | Out-Null
& docker run --rm -v "${repoRoot}:/repo" -v "${frameDir}:/out" $ImageName "ffmpeg -y -i '$gifRel' -vf reverse -frames:v 1 /out/lastframe.png"
$frame = Join-Path $frameDir "lastframe.png"
if (Test-Path -LiteralPath $frame) {
    Write-Host "Last frame (VERIFY it shows the real output, not an empty prompt): $frame" -ForegroundColor Yellow
    if (-not $NoOpenFrame) { Invoke-Item -LiteralPath $frame }
} else {
    Write-Warning "Could not extract the last frame; open the GIF and check its final frame manually."
}
