# Organizations — Exclusivity sample demo tape.
# Record with VHS (https://github.com/charmbracelet/vhs), from the repo root:
#   vhs samples/organizations-exclusivity/demo.tape
# Produces samples/organizations-exclusivity/demo.gif. Requires the .NET 10 SDK + pwsh.
#
# VHS renders reliably on Linux (see .github/workflows/demo-gif.yml); it is flaky on native
# Windows, so on Windows record it inside Docker (base ghcr.io/charmbracelet/vhs + the .NET SDK
# + a real standalone pwsh, not the dotnet-tool shim). Warm the build first (dotnet build
# src/Linkuity.Cli) so the run finishes inside the Sleep window below.

Output samples/organizations-exclusivity/demo.gif

Set Shell pwsh
Set FontSize 16
Set Width 1280
Set Height 940
Set Padding 20
Set TypingSpeed 40ms

Type "# Two unrelated firms share a serviced-office reception phone + address."
Enter
Sleep 700ms
Type "# Only their registration numbers differ - and registration_number is Exclusive."
Enter
Sleep 900ms

Type "pwsh -File scripts/Run-Scenario.ps1 -ScenarioPath samples/organizations-exclusivity"
Enter
Sleep 30s
