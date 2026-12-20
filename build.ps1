param([string] $Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (!(Test-Path $Compiler)) { $Compiler = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
    if (!(Test-Path $Compiler)) { throw 'Install Inno Setup 6 or pass -Compiler' }
    dotnet restore tests/Regression.csproj
    if ($LASTEXITCODE) { throw 'Restore failed' }
    dotnet build tests/Regression.csproj -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Build failed' }
    dotnet run --project tests/Regression.csproj -c Release --no-build
    if ($LASTEXITCODE) { throw 'Regression failed' }
    dotnet publish GlassDock.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/1.0.0/publish
    if ($LASTEXITCODE) { throw 'Publish failed' }
    & $Compiler /Qp packaging/GlassDock.iss
    if ($LASTEXITCODE) { throw 'Setup compilation failed' }
    $zip = 'artifacts/1.0.0/GlassDock-Portable-win-x64.zip'
    Compress-Archive -Path artifacts/1.0.0/publish/GlassDock.exe -DestinationPath $zip -Force
    Get-FileHash -Algorithm SHA256 -Path $zip,artifacts/1.0.0/GlassDock-Setup.exe |
        ForEach-Object { "$($_.Hash)  $([IO.Path]::GetRelativePath((Resolve-Path artifacts/1.0.0).Path, $_.Path))" } |
        Set-Content artifacts/1.0.0/SHA256SUMS.txt -Encoding ascii
} finally { Pop-Location }
