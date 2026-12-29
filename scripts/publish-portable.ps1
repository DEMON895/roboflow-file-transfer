param(
    [ValidateSet("x64", "ARM64")]
    [string[]]$Architecture = @("x64"),
    [string]$OutputDirectory = "dist\portable"
)

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "Roboflow\Roboflow.csproj"
$artifactRoot = if ([IO.Path]::IsPathRooted($OutputDirectory)) {
    [IO.Path]::GetFullPath($OutputDirectory)
} else {
    [IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDirectory))
}
$version = "0.1"

foreach ($arch in $Architecture) {
    $runtimeIdentifier = if ($arch -eq "ARM64") { "win-arm64" } else { "win-x64" }
    $publishDirectory = Join-Path $artifactRoot "$runtimeIdentifier\publish"
    $zipPath = Join-Path $artifactRoot "ROBOFLOW-v$version-$runtimeIdentifier.zip"

    if (Test-Path -LiteralPath $publishDirectory) {
        throw "Publish directory already exists: $publishDirectory. Remove that generated directory before publishing again."
    }
    if (Test-Path -LiteralPath $zipPath) {
        throw "Release archive already exists: $zipPath. Move or remove that generated archive before publishing again."
    }

    [void][IO.Directory]::CreateDirectory($publishDirectory)
    $platform = if ($arch -eq "ARM64") { "ARM64" } else { "x64" }
    $publishDirProperty = "-p:PublishDir=$publishDirectory\"
    $publishArguments = @(
        "publish",
        $projectPath,
        "--configuration", "Release",
        "--runtime", $runtimeIdentifier,
        "--self-contained", "true",
        "-p:WindowsAppSDKSelfContained=true",
        "-p:DebugSymbols=false",
        "-p:DebugType=None",
        "-p:Platform=$platform",
        $publishDirProperty
    )

    & dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $runtimeIdentifier."
    }

    $executablePath = Join-Path $publishDirectory "Roboflow.exe"
    if (-not (Test-Path -LiteralPath $executablePath)) {
        throw "Published executable was not found: $executablePath"
    }

    foreach ($document in @("LICENSE", "README.md", "RELEASE_NOTES.md")) {
        Copy-Item -LiteralPath (Join-Path $repoRoot $document) -Destination $publishDirectory
    }

    Compress-Archive -Path (Join-Path $publishDirectory "*") `
        -DestinationPath $zipPath -CompressionLevel Optimal
    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    "$hash  $(Split-Path -Leaf $zipPath)" |
        Set-Content -LiteralPath "$zipPath.sha256" -Encoding ascii
    Write-Host "Created $zipPath"
    Write-Host "SHA-256 $hash"
}
