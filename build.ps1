param(
    [Parameter(Mandatory)][string]$Game,
    [ValidateSet("Full", "Workshop")][string[]]$Edition = @("Full", "Workshop"),
    [string]$Dotnet = "dotnet"
)
$ErrorActionPreference = "Stop"
$gameDir = (Resolve-Path -LiteralPath $Game).Path
$manifest = Join-Path $PSScriptRoot "SpireAdvisorCoop.json"
$version = (Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json).version
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($target in $Edition) {
    & $Dotnet build "$PSScriptRoot/SpireAdvisorCoop.csproj" -c Release "-p:Game=$gameDir" "-p:Edition=$target" "-p:Version=$version"
    if ($LASTEXITCODE) { throw "Build failed ($target)" }
    $files = @(
        "$PSScriptRoot/bin/$target/Release/net9.0/SpireAdvisorCoop.dll"
        $manifest
        "$PSScriptRoot/SpireAdvisor-LICENSE.txt"
    )
    if ($target -eq "Full") {
        $files += @("watch.py","coop_gpu.py","sitecustomize.py") | ForEach-Object { "$PSScriptRoot/src/Full/$_" }
    }
    $out = Join-Path $PSScriptRoot "artifacts/$target"
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $suffix = if ($target -eq "Workshop") { "-Workshop" } else { "" }
    $zip = "$out/SpireAdvisorCoop-$version$suffix.zip"
    $temp = "$out/$([Guid]::NewGuid()).zip"
    $archive = [IO.Compression.ZipFile]::Open($temp, "Create")
    try {
        foreach ($file in $files) {
            $name = "SpireAdvisorCoop/$(Split-Path $file -Leaf)"
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, $name)
        }
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $temp -Destination $zip -Force
    Write-Output $zip
}
