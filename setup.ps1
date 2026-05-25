#requires -Version 5.1
<#
.SYNOPSIS
  Instala e verifica os pre-requisitos de software da POC do Controller Mapper.

.DESCRIPTION
  Usa o winget para instalar/verificar:
    - .NET 8 SDK            (Microsoft.DotNet.SDK.8)
    - ViGEmBus              (ViGEm.ViGEmBus)   -> driver do controle virtual
    - HidHide               (Nefarius.HidHide) -> driver para ocultar o controle fisico

  Os dois ultimos sao drivers de modo kernel: execute este script como ADMINISTRADOR.

.PARAMETER SkipDrivers
  Nao instala ViGEmBus/HidHide (util se ja estiverem instalados).

.PARAMETER SkipDotnet
  Nao instala o .NET SDK.

.EXAMPLE
  # PowerShell aberto como Administrador, na pasta do projeto:
  powershell -ExecutionPolicy Bypass -File .\setup.ps1
#>

[CmdletBinding()]
param(
    [switch]$SkipDrivers,
    [switch]$SkipDotnet
)

function Write-Step($m) { Write-Host "`n==> $m" -ForegroundColor Cyan }
function Write-Ok($m)   { Write-Host "  [ok]    $m" -ForegroundColor Green }
function Write-Note($m) { Write-Host "  [aviso] $m" -ForegroundColor Yellow }
function Write-Bad($m)  { Write-Host "  [erro]  $m" -ForegroundColor Red }

Write-Host "=============================================="
Write-Host " Controller Mapper - setup de pre-requisitos"
Write-Host "=============================================="

# --- Administrador? -------------------------------------------------
$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltinRole]::Administrator)
if (-not $isAdmin) {
    Write-Note "Nao esta como Administrador. Os drivers exigem elevacao (vai aparecer UAC),"
    Write-Note "mas o ideal e reabrir o PowerShell como Administrador antes de rodar."
}

# --- winget disponivel? --------------------------------------------
Write-Step "Verificando winget"
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    Write-Bad "winget nao encontrado. Instale o 'App Installer' pela Microsoft Store e rode de novo."
    exit 1
}
Write-Ok "winget disponivel"

function Ensure-Package {
    param([string]$Id, [string]$Nome)
    Write-Step "Instalando/verificando: $Nome  ($Id)"
    $existing = winget list --id $Id -e 2>$null | Select-String -SimpleMatch $Id
    if ($existing) { Write-Ok "$Nome ja esta instalado"; return }
    winget install -e --id $Id --accept-package-agreements --accept-source-agreements
    if ($LASTEXITCODE -eq 0) { Write-Ok "$Nome instalado com sucesso" }
    else { Write-Bad "Falha ao instalar $Nome (codigo de saida $LASTEXITCODE)" }
}

# --- Instalacoes ---------------------------------------------------
if (-not $SkipDotnet)  { Ensure-Package -Id 'Microsoft.DotNet.SDK.8' -Nome '.NET 8 SDK' }
if (-not $SkipDrivers) {
    Ensure-Package -Id 'ViGEm.ViGEmBus'   -Nome 'ViGEmBus (controle virtual)'
    Ensure-Package -Id 'Nefarius.HidHide' -Nome 'HidHide (ocultar fisico)'
}

# --- Verificacao final ---------------------------------------------
Write-Step "Verificacao final"

if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $ver = (& dotnet --version) 2>$null
    Write-Ok ".NET SDK detectado: $ver"
} else {
    Write-Note ".NET SDK ainda nao visivel nesta sessao. Feche e reabra o terminal."
}

$svc = Get-Service -Name 'HidHide' -ErrorAction SilentlyContinue
if ($svc) { Write-Ok "Servico HidHide presente (status: $($svc.Status))" }
else      { Write-Note "Servico HidHide nao detectado ainda - pode exigir reinicializacao." }

# ViGEmBus aparece como dispositivo de sistema; checagem leve via winget
$vigem = winget list --id 'ViGEm.ViGEmBus' -e 2>$null | Select-String -SimpleMatch 'ViGEm'
if ($vigem) { Write-Ok "ViGEmBus presente" }
else        { Write-Note "ViGEmBus nao confirmado via winget - verifique apos reiniciar." }

# --- Proximos passos -----------------------------------------------
Write-Host "`n==================== PROXIMOS PASSOS ====================" -ForegroundColor Cyan
Write-Host @"
1) REINICIE o Windows se ViGEmBus ou HidHide foram instalados agora.
   Drivers de kernel costumam so ficar 100% ativos apos um reboot.

2) Gamepad tester (inspecao visual):
   - Win+R  ->  joy.cpl
   - ou um site de 'gamepad tester' no navegador.

3) 8BitDo: ligue no MODO certo (combinacao varia por modelo):
   - DInput/generico:  segure START + B ao ligar
   - XInput (Xbox):    segure START + X ao ligar
   Veja o manual do seu modelo. O DS4 via cabo USB ja aparece direto.

4) Rode o Experimento 1 (leitura HID):
     cd src\ControllerMapper.Poc
     dotnet run
"@ -ForegroundColor Gray
