param([string]$Dotnet = 'dotnet')

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$name = 'MiniAec'
$root = Join-Path $PSScriptRoot "src/$name"
$project = Join-Path $root "$name.csproj"
[xml]$xml = Get-Content -LiteralPath $project -Raw
$version = $xml.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$') {
  throw "Invalid release version: $version"
}

$stage = Join-Path $PSScriptRoot ".temp/package-release/$([guid]::NewGuid())"
$output = Join-Path $root "bin/$name-v$version-win-x64.exe"

Push-Location $PSScriptRoot
try {
  & $Dotnet publish $project -c Release -r win-x64 --no-self-contained -o $stage
  if ($LASTEXITCODE -ne 0) { throw "Publish failed ($LASTEXITCODE)" }

  $files = @(Get-ChildItem -LiteralPath $stage -Force)
  if ($files.Count -ne 1 -or $files[0].Name -ne "$name.exe" -or $files[0].PSIsContainer) {
    throw "Expected only $name.exe in $stage. Found: $($files.Name -join ', ')"
  }
  $exe = $files[0]
  if ($exe.VersionInfo.ProductVersion.Split('+')[0] -ne $version.Split('+')[0]) {
    throw "Unexpected EXE version: $($exe.VersionInfo.ProductVersion)"
  }

  Move-Item -LiteralPath $exe.FullName -Destination $output -Force
  [IO.Directory]::Delete($stage)
  Write-Output $output
}
finally { Pop-Location }
