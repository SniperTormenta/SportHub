$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot\.."
$sdk = dotnet --version
$targets = Join-Path (Split-Path (Get-Command dotnet).Source) "sdk\$sdk\Sdks\Microsoft.NET.Sdk.WindowsDesktop\targets\Microsoft.WinFX.targets"
$framework = "$env:USERPROFILE\.nuget\packages\microsoft.netframework.referenceassemblies.net48\1.0.3\build\"
dotnet build SportHubBase/SportHubBase.csproj --no-restore -c Debug "-p:TargetFrameworkRootPath=$framework" "-p:CustomAfterMicrosoftCommonTargets=$targets" -p:IncludePackageReferencesDuringMarkupCompilation=false
exit $LASTEXITCODE
