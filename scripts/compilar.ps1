<#
.SYNOPSIS
  Deixa o WinPE Builder COMPILADO: build Release + testes + publicacao do executavel x64 em dist\x64.
.DESCRIPTION
  Regra do projeto (AGENTS.md): ao fim de todo prompt concluido com sucesso, rode este script. Para no primeiro erro
  (nao publica um executavel quebrado) e devolve codigo de saida diferente de zero.
#>
[CmdletBinding()]
param(
    [ValidateSet('x86', 'x64', 'ambos')]
    [string]$Arch = 'x64'
)

$ErrorActionPreference = 'Stop'
$raiz = Split-Path -Parent $PSScriptRoot
$sln = Join-Path $raiz 'src/WinPEBuilder.sln'

function Invoke-Passo([string]$nome, [scriptblock]$acao) {
    Write-Output "== $nome"
    & $acao
    if ($LASTEXITCODE -ne 0) { throw "Falhou: $nome (codigo $LASTEXITCODE)" }
}

Push-Location $raiz
try {
    Invoke-Passo 'Build Release' { dotnet build $sln -c Release --nologo -v q }
    Invoke-Passo 'Testes' { dotnet test $sln -c Release --no-build --nologo }
    Invoke-Passo "Publicando ($Arch) em dist" { & (Join-Path $raiz 'run.ps1') -Project (Join-Path $raiz 'src/WinPEBuilder.App/WinPEBuilder.App.csproj') -Arch $Arch -NoRun -FecharEmExecucao }
    $exe = Join-Path $raiz "dist/$Arch/WinPEBuilder.exe"
    if (-not (Test-Path $exe)) { throw "Executavel nao encontrado: $exe" }
    $info = Get-Item $exe
    Write-Output ("COMPILADO: {0} ({1:N1} MB, {2:dd/MM/yyyy HH:mm:ss})" -f $info.FullName, ($info.Length / 1MB), $info.LastWriteTime)
}
finally {
    Pop-Location
}
