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
    foreach ($project in @('Ketarin.Desktop', 'Ketarin.Cli', 'Ketarin.Updater')) {
        $arguments = @('publish', "$project/$project.csproj", '-c', 'Release', '--self-contained', 'false', '-p:CopyOutputSymbolsToPublishDirectory=false', '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $publish)
        if ($NoRestore) { $arguments += '--no-restore' }
        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "Publish failed: $project" }
    }
    # Strip any stale copied debug symbols from the newly created publish directory.
    Get-ChildItem -LiteralPath $publish -Filter *.pdb -File -Recurse | ForEach-Object { Remove-Item -LiteralPath $_.FullName }
    Copy-Item README.md,LICENSE,THIRD-PARTY-NOTICES.md,CREDITS.md,CHANGELOG.md,SECURITY.md -Destination $publish
    Copy-Item -LiteralPath licenses,docs -Destination $publish -Recurse
    # The updater and packager use the same reviewed, ordinally sorted inventory.
    $names = [IO.File]::ReadAllLines((Join-Path $root 'Ketarin.Core\PackageFiles.txt'))
    $actual = @(Get-ChildItem -LiteralPath $publish -Recurse -File -Force | ForEach-Object {
        $_.FullName.Substring($publish.Length + 1).Replace('\','/')
    })
    if (Compare-Object $names $actual -CaseSensitive) { throw 'Unexpected publish inventory. Review PackageFiles.txt.' }
    $version = ([xml](Get-Content -Raw Directory.Build.props)).Project.PropertyGroup[0].Version
    $lines = @("Ketarin Windows x64 $version") + @(foreach ($name in $names) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $publish $name) -Algorithm SHA256).Hash
        $hash.ToLowerInvariant() + '  ' + $name
    })
    [IO.File]::WriteAllText((Join-Path $publish 'Ketarin.package'), ($lines -join "`n") + "`n", [Text.Encoding]::ASCII)
    Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $zip
    Write-Host "Created $zip"
}
finally { Pop-Location }




