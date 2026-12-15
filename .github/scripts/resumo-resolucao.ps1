[CmdletBinding()]
param(
    [string]$DirectoryBuildProps = "Directory.Build.props",
    [string]$CargoTomlPath = "agent-rs/Cargo.toml",
    [string]$CargoLockPath = "agent-rs/Cargo.lock",
    [string[]]$NuGetAssets = @(),
    [switch]$VerificarBloqueado,
    [switch]$SemFerramentas,
    [string]$SaidaPath,
    [string]$CompararCom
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

# Uma versao atende ao requisito quando o prefixo numerico do manifesto casa com o lock
# (1 aceita 1.x; 0.62.2 so aceita 0.62.2). Requisito nao numerico fica fora da checagem.
function Requisito-Atendido([string]$requisito, [string]$versao) {
    $m = [regex]::Match($requisito, '^\s*[=^~<>\s]*([0-9]+(?:\.[0-9]+){0,2})')
    if (-not $m.Success) { return $true }
    $prefixo = $m.Groups[1].Value
    if ($versao -eq $prefixo) { return $true }
    return $versao.StartsWith($prefixo + '.')
}

foreach ($arquivo in @($DirectoryBuildProps, $CargoTomlPath, $CargoLockPath)) {
    if (-not (Test-Path -LiteralPath $arquivo)) { Falhar "arquivo ausente: $arquivo" }
}

[xml]$props = Get-Content -LiteralPath $DirectoryBuildProps -Raw
$appVer = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($appVer)) { Falhar "versao do app ausente em $DirectoryBuildProps" }
$appVer = $appVer.Trim()

$toml = Get-Content -LiteralPath $CargoTomlPath -Raw
$mVersao = [regex]::Match($toml, '(?ms)^\[package\].*?^version\s*=\s*"([^"]+)"')
if (-not $mVersao.Success) { Falhar "versao do pacote ausente em $CargoTomlPath" }
$cargoVer = $mVersao.Groups[1].Value.Trim()
if ($cargoVer -ne $appVer) {
    Falhar "versao duplicada divergente: app=$appVer cargo=$cargoVer"
}

$deps = [ordered]@{}
$secao = [regex]::Match($toml, '(?ms)^\[dependencies\]\s*(.*?)(?=^\[|\z)')
if ($secao.Success) {
    foreach ($bloco in [regex]::Matches($secao.Groups[1].Value,
            '(?ms)^\s*([A-Za-z0-9_\-]+)\s*=\s*(.+?)(?=^\s*[A-Za-z0-9_\-]+\s*=|\z)')) {
        $nome = $bloco.Groups[1].Value
        $corpo = $bloco.Groups[2].Value
        if ($corpo -match '(?m)^\s*path\s*=' -or $corpo -match '(?m)^\s*git\s*=') { continue }
        if ($corpo -match 'version\s*=\s*"([^"]+)"') { $deps[$nome] = $Matches[1] }
        elseif ($corpo -match '^\s*"([^"]+)"') { $deps[$nome] = $Matches[1] }
    }
}
foreach ($item in [regex]::Matches($toml, '(?ms)^\[dependencies\.([A-Za-z0-9_\-]+)\]\s*(.*?)(?=^\[|\z)')) {
    $nome = $item.Groups[1].Value
    if ($item.Groups[2].Value -match '(?m)^\s*version\s*=\s*"([^"]+)"') { $deps[$nome] = $Matches[1] }
}

$lock = Get-Content -LiteralPath $CargoLockPath -Raw
$pacotes = @{}
foreach ($bloco in [regex]::Split($lock, '(?m)^\[\[package\]\]\s*$')) {
    $nome = [regex]::Match($bloco, '(?m)^name\s*=\s*"([^"]+)"')
    $versao = [regex]::Match($bloco, '(?m)^version\s*=\s*"([^"]+)"')
    if ($nome.Success -and $versao.Success) { $pacotes[$nome.Groups[1].Value] = $versao.Groups[1].Value }
}

$erros = @()
# Só o Cargo entra em modo bloqueado. O lock NuGet (packages.lock.json) fica como piloto separado dos executáveis,
# e o inventário abaixo cobre os dois ecossistemas sem exigir --locked-mode do .NET.
foreach ($nome in $deps.Keys) {
    if (-not $pacotes.ContainsKey($nome)) {
        $erros += "manifesto pede '$nome' sem entrada no Cargo.lock"
        continue
    }
    if (-not (Requisito-Atendido $deps[$nome] $pacotes[$nome])) {
        $erros += "'$nome' exige $($deps[$nome]) mas o lock fixa $($pacotes[$nome])"
    }
}
if ($VerificarBloqueado -and $erros.Count -gt 0) {
    foreach ($erro in $erros) { Write-Host "FALHOU  modo bloqueado: $erro" }
    exit 1
}

$listaAssets = @()
foreach ($origem in $NuGetAssets) {
    foreach ($parte in ($origem -split ',')) {
        if (-not [string]::IsNullOrWhiteSpace($parte)) { $listaAssets += (Caminho-Absoluto $parte.Trim()) }
    }
}
if ($listaAssets.Count -eq 0) {
    $pastaSrc = Join-Path (Get-Location).Path 'src'
    if (Test-Path -LiteralPath $pastaSrc) {
        $listaAssets = @(Get-ChildItem -LiteralPath $pastaSrc -Recurse -Filter project.assets.json -File -ErrorAction SilentlyContinue |
            Sort-Object FullName | ForEach-Object { $_.FullName })
    }
}

$nuget = @{}
foreach ($assets in $listaAssets) {
    if (-not (Test-Path -LiteralPath $assets)) { Falhar "project.assets.json ausente: $assets" }
    try { $json = Get-Content -LiteralPath $assets -Raw | ConvertFrom-Json }
    catch { Falhar "project.assets.json invalido: $assets" }
    if ($json.libraries) {
        foreach ($prop in $json.libraries.PSObject.Properties) {
            if ($prop.Value.type -ne 'package') { continue }
            $m = [regex]::Match($prop.Name, '^([^/]+)/([^/]+)$')
            if ($m.Success) { $nuget["$($m.Groups[1].Value)/$($m.Groups[2].Value)"] = $true }
        }
    }
}

$ferramentas = @()
if (-not $SemFerramentas) {
    foreach ($comando in @('dotnet', 'rustc', 'cargo')) {
        $saida = $null
        try { $saida = (& $comando --version 2>$null | Select-Object -First 1) } catch { $saida = $null }
        if ([string]::IsNullOrWhiteSpace($saida)) { $ferramentas += "FERRAMENTA $comando=ausente" }
        else { $ferramentas += "FERRAMENTA $comando=$($saida.Trim())" }
    }
}

$cargoLinhas = @($pacotes.Keys | Sort-Object | ForEach-Object { "CARGO pacote=$_ versao=$($pacotes[$_])" })
$nugetLinhas = @($nuget.Keys | Sort-Object | ForEach-Object {
    $p = $_ -split '/', 2
    "NUGET pacote=$($p[0]) versao=$($p[1])"
})

$ecossistemas = 'cargo'
if ($nugetLinhas.Count -gt 0) { $ecossistemas = 'cargo,dotnet' }

$linhas = @()
$linhas += "RESOLUCAO app=$appVer cargo_componentes=$($cargoLinhas.Count) nuget_componentes=$($nugetLinhas.Count) ecossistemas=$ecossistemas"
$linhas += $ferramentas
if ($nugetLinhas.Count -eq 0) { $linhas += 'NUGET status=ausente projeto_sem_assets' }
$linhas += $cargoLinhas
$linhas += $nugetLinhas
$linhas += "INVENTARIO ecossistemas=$ecossistemas cargo_componentes=$($cargoLinhas.Count) nuget_componentes=$($nugetLinhas.Count) rust=ThgAgent"

if ($CompararCom) {
    $anteriorPath = Caminho-Absoluto $CompararCom
    if (-not (Test-Path -LiteralPath $anteriorPath)) { Falhar "resolucao anterior ausente: $anteriorPath" }
    $anterior = @(Get-Content -LiteralPath $anteriorPath)
    $diferencas = @(Compare-Object -ReferenceObject $anterior -DifferenceObject $linhas)
    if ($diferencas.Count -gt 0) {
        foreach ($d in $diferencas) { Write-Host "DIVERGE $($d.SideIndicator) $($d.InputObject)" }
        Falhar 'resolucao divergente entre duas leituras do mesmo SHA'
    }
}

if ($SaidaPath) {
    $destino = Caminho-Absoluto $SaidaPath
    [System.IO.File]::WriteAllLines($destino, [string[]]$linhas, [System.Text.UTF8Encoding]::new($false))
}

foreach ($linha in $linhas) { Write-Host $linha }
exit 0
