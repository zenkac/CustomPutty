param(
    [string[]]$Suite=@('ftp-delete','ftp-explorer','ftp-tools','ftp-drag','ftp-ui'),
    [string]$Executable
)
$ErrorActionPreference='Stop'
$taskRoot=Split-Path -Parent $PSScriptRoot
if(-not $Executable){
    # Default: the portable build of the version in src\EquipLink.csproj (same folder build.ps1 -Portable writes).
    $taskVersion=([xml](Get-Content -Raw -LiteralPath (Join-Path $taskRoot 'src\EquipLink.csproj'))).Project.PropertyGroup.Version|Where-Object{$_}|Select-Object -First 1
    $Executable=Join-Path $taskRoot "artifacts\portable-v$taskVersion\EquipLink.exe"
}
$taskExe=(Resolve-Path -LiteralPath $Executable).Path
$taskAllowed=@('self','dialog','login','smoke','focus','theme','ftp','ftp-tools','ftp-ui','ftp-drag','ftp-explorer','ftp-delete','sftp','vi','shell','cli','a11y','render')
$taskPreviousFixture=$env:EQUIPLINK_SFTP_FIXTURE
$env:EQUIPLINK_SFTP_FIXTURE=Join-Path $PSScriptRoot 'sftp-fixture.py'
$taskRun=Get-Date -Format 'yyyyMMdd-HHmmss-fff'
try {
    foreach($taskSuite in $Suite) {
        if($taskSuite -notin $taskAllowed){throw ('Unknown test suite: '+$taskSuite)}
        $taskOutput=Join-Path $taskRoot ('artifacts\tests\'+$taskRun+'-'+$taskSuite)
        if(Test-Path -LiteralPath $taskOutput){throw 'Test directory already exists'}
        $taskProcess=Start-Process -FilePath $taskExe -ArgumentList @('--'+$taskSuite+'-test',('"'+$taskOutput+'"')) -WindowStyle Hidden -Wait -PassThru
        if($taskProcess.ExitCode -ne 0) {
            $taskError=Join-Path $taskOutput 'startup-error.txt'
            if(Test-Path -LiteralPath $taskError){Get-Content -LiteralPath $taskError}
            throw ($taskSuite+' failed with exit '+$taskProcess.ExitCode)
        }
        Write-Output ($taskSuite+': passed; reports in '+$taskOutput)
    }
} finally {$env:EQUIPLINK_SFTP_FIXTURE=$taskPreviousFixture}
