param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts'),
    [switch]$NoRestore
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$publish = Join-Path $output 'publish'
$zip = Join-Path $output 'Ketarin-Windows-x64.zip'
if ((Test-Path -LiteralPath $publish) -or (Test-Path -LiteralPath $zip)) {
    throw 'Publish directory or ZIP already exists. Choose a different -OutputDirectory.'
}
if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64' -or
    [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
    throw 'Run this script on Windows x64 with an x64 shell and SDK.'
}
New-Item -ItemType Directory -Path $publish -Force | Out-Null
Push-Location $root
try {
    foreach ($project in @('Ketarin.Desktop', 'Ketarin.Cli')) {
        $arguments = @('publish', "$project/$project.csproj", '-c', 'Release', '--self-contained', 'false', '-p:CopyOutputSymbolsToPublishDirectory=false', '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $publish)
        if ($NoRestore) { $arguments += '--no-restore' }
        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $project" }
    }
    # Strip any stale copied debug symbols from the newly created publish directory.
    Get-ChildItem -LiteralPath $publish -Filter *.pdb -File -Recurse | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
    Copy-Item README.md,LICENSE,THIRD-PARTY-NOTICES.md,CREDITS.md,CHANGELOG.md,SECURITY.md -Destination $publish
    Copy-Item -LiteralPath licenses,docs -Destination $publish -Recurse
    Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
    Write-Host "Created $zip"
}
finally { Pop-Location }




