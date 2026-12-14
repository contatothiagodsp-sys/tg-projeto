[CmdletBinding()]
param(
    [string]$PropsPath = "Directory.Build.props",
    [string]$CargoTomlPath = "agent-rs/Cargo.toml",
    [string]$AgentExePath = "agent-rs/target/release/ThgAgent.exe",
    [switch]$RequireBinary
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

if (-not (Test-Path -LiteralPath $PropsPath)) {
    throw "Directory.Build.props não encontrado: $PropsPath"
}
if (-not (Test-Path -LiteralPath $CargoTomlPath)) {
    throw "Cargo.toml do agente não encontrado: $CargoTomlPath"
}

[xml]$propsXml = Get-Content -LiteralPath $PropsPath -Raw
$propsVer = ($propsXml.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if ([string]::IsNullOrWhiteSpace($propsVer)) {
    throw "Elemento <Version> não encontrado em $PropsPath."
}
$propsVer = $propsVer.Trim()

$cargoText = Get-Content -LiteralPath $CargoTomlPath -Raw
$cargoVer = $null
if ($cargoText -match '(?ms)^\[package\].*?^version\s*=\s*"([^"]+)"') {
    $cargoVer = $Matches[1].Trim()
}
if ([string]::IsNullOrWhiteSpace($cargoVer)) {
    throw "Campo version não encontrado em $CargoTomlPath."
}

if ($cargoVer -ne $propsVer) {
    throw "Versão divergente do ThgAgent: $CargoTomlPath tem '$cargoVer', mas $PropsPath exige '$propsVer'."
}

if ($RequireBinary) {
    if (-not (Test-Path -LiteralPath $AgentExePath)) {
        throw "ThgAgent.exe não encontrado após compilação: $AgentExePath"
    }
    $exeTime = (Get-Item -LiteralPath $AgentExePath).LastWriteTimeUtc
    $tomlTime = (Get-Item -LiteralPath $CargoTomlPath).LastWriteTimeUtc
    if ($exeTime -lt $tomlTime) {
        throw "ThgAgent.exe ($exeTime) está mais antigo que $CargoTomlPath ($tomlTime)."
    }
}

Write-Host "OK: versão do ThgAgent ($cargoVer) confere com Directory.Build.props ($propsVer)."
