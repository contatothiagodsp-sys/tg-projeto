[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('estavel', 'beta', 'tag')][string]$Canal,
    [Parameter(Mandatory)][string]$Versao,
    [string]$PastaDist = 'dist',
    [string]$PastaRaiz = '.',
    [string]$SbomPath = 'sbom/tHgOptimization-sbom.json',
    [string]$Saida = 'SHA256SUMS.txt',
    [switch]$ConferirSomente
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

function Falhar([string]$texto) {
    Write-Host "FALHOU  $texto"
    exit 1
}

function Caminho-Absoluto([string]$caminho) {
    if ([System.IO.Path]::IsPathRooted($caminho)) { return $caminho }
    return (Join-Path (Get-Location).Path $caminho)
}

$dist = Caminho-Absoluto $PastaDist
$raiz = Caminho-Absoluto $PastaRaiz
$sbom = Caminho-Absoluto $SbomPath
$saidaAbs = Caminho-Absoluto $Saida

$setupVersionado = Join-Path $dist "tHgOptimization-Setup-$Versao.exe"
$setupFixo = Join-Path $dist 'tHgOptimization-Setup.exe'
$portatil = Join-Path $raiz 'tHgOptimization-portatil.zip'
$exe = Join-Path $dist 'tHgOptimization.exe'

# Cada canal empacota nomes diferentes: latest manda os dois setups, beta so o versionado, a tag so o fixo.
$permitidos = @()
switch ($Canal) {
    'estavel' { $permitidos = @($setupVersionado, $setupFixo, $portatil, $exe) }
    'beta' { $permitidos = @($setupVersionado, $portatil, $exe) }
    'tag' { $permitidos = @($setupFixo, $portatil, $exe) }
}
if ($Canal -ne 'beta' -and (Test-Path -LiteralPath $sbom)) { $permitidos += $sbom }

$mapa = @{}
foreach ($arquivo in $permitidos) { $mapa[(Split-Path -Leaf $arquivo)] = $arquivo }
$esperados = @($mapa.Keys | Sort-Object)

function Validar-Somas {
    if (-not (Test-Path -LiteralPath $saidaAbs)) { Falhar "arquivo de somas ausente: $saidaAbs" }
    $nomes = @()
    foreach ($linha in (Get-Content -LiteralPath $saidaAbs)) {
        if ([string]::IsNullOrWhiteSpace($linha)) { continue }
        $m = [regex]::Match($linha, '^[0-9a-fA-F]{64}\s{2}(.+)$')
        if (-not $m.Success) { Falhar "linha de somas invalida: $linha" }
        $nomes += $m.Groups[1].Value
    }

    $erros = @()
    foreach ($nome in $esperados) {
        if ($nomes -notcontains $nome) { $erros += "ausente da lista: $nome" }
        if (-not (Test-Path -LiteralPath $mapa[$nome])) { $erros += "arquivo ausente: $nome" }
    }
    foreach ($nome in $nomes) {
        if ($esperados -notcontains $nome) { $erros += "inesperado no canal $($Canal): $nome" }
    }
    if ($erros.Count -gt 0) {
        foreach ($erro in $erros) { Write-Host "FALHOU  $erro" }
        exit 1
    }
}

if ($ConferirSomente) {
    Validar-Somas
    Write-Host "OK      somas do canal $Canal conferem com os nomes empacotados"
    exit 0
}

$faltando = @($permitidos | Where-Object { -not (Test-Path -LiteralPath $_) })
if ($faltando.Count -gt 0) {
    foreach ($arquivo in $faltando) {
        Write-Host "FALHOU  pacote $Canal sem arquivo esperado: $(Split-Path -Leaf $arquivo)"
    }
    exit 1
}

$linhas = @(foreach ($nome in $esperados) {
    $hash = (Get-FileHash -LiteralPath $mapa[$nome] -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $nome"
})
[System.IO.File]::WriteAllLines($saidaAbs, [string[]]$linhas, [System.Text.UTF8Encoding]::new($false))

Validar-Somas
foreach ($linha in $linhas) { Write-Host $linha }
Write-Host "OK      somas do canal $Canal geradas a partir dos nomes empacotados"
exit 0
