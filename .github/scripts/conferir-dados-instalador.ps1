[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Fixture,
    [Parameter(Mandatory)][string]$Antes,
    [Parameter(Mandatory)][string]$Depois
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

function Falhar([string]$texto) {
    Write-Host "FALHOU  $texto"
    exit 1
}

function Ler-Json([string]$caminho, [string]$rotulo) {
    if (-not (Test-Path -LiteralPath $caminho)) {
        Falhar "$rotulo ausente: $caminho"
    }
    try {
        return (Get-Content -LiteralPath $caminho -Raw -Encoding UTF8 | ConvertFrom-Json)
    }
    catch {
        Falhar "$rotulo não é JSON válido: $($_.Exception.Message)"
    }
}

function Igual($a, $b) {
    if ($null -eq $a -or $null -eq $b) { return ($null -eq $a -and $null -eq $b) }
    if ($a -is [bool] -or $b -is [bool]) { return ([bool]$a) -eq ([bool]$b) }
    if ($a -is [ValueType] -and $b -is [ValueType] -and $a -isnot [string]) { return ([double]$a) -eq ([double]$b) }
    return [string]$a -ceq [string]$b
}

$fx = Ler-Json $Fixture 'fixture'
if ($null -eq $fx.preferencia -or $null -eq $fx.sessao -or $null -eq $fx.original -or [string]::IsNullOrWhiteSpace([string]$fx.original.chave)) {
    Falhar 'fixture sem preferência, sessão ou original'
}

function Confere-Logica($snap, [string]$rotulo) {
    if ($null -eq $snap -or $null -eq $snap.preferencia) {
        Falhar "$rotulo sem preferência (fixture ausente)"
    }
    foreach ($prop in $fx.preferencia.PSObject.Properties) {
        $alvo = $snap.preferencia.PSObject.Properties[$prop.Name]
        if ($null -eq $alvo -or -not (Igual $alvo.Value $prop.Value)) {
            Falhar "${rotulo}: preferência $($prop.Name) não confere com a fixture"
        }
    }
    if ($null -eq $snap.sessao -or @($snap.sessao).Count -eq 0) {
        Falhar "$rotulo sem sessão (fixture ausente)"
    }
    $achouSessao = $false
    foreach ($s in @($snap.sessao)) {
        $bate = $true
        foreach ($campo in @('Game', 'Minutes', 'AvgFps', 'Low1Fps', 'AfterTurbo')) {
            $alvo = $s.PSObject.Properties[$campo]
            $esp = $fx.sessao.PSObject.Properties[$campo]
            if ($null -eq $alvo -or $null -eq $esp -or -not (Igual $alvo.Value $esp.Value)) { $bate = $false; break }
        }
        if ($bate) { $achouSessao = $true; break }
    }
    if (-not $achouSessao) {
        Falhar "$rotulo sem a sessão da fixture"
    }
    if ($null -eq $snap.original) {
        Falhar "$rotulo sem originais (fixture ausente)"
    }
    $chave = [string]$fx.original.chave
    $propOriginal = $snap.original.PSObject.Properties[$chave]
    if ($null -eq $propOriginal) {
        Falhar "$rotulo sem o original '$chave' (fixture ausente)"
    }
    if (-not (Igual $propOriginal.Value $fx.original.valor)) {
        Falhar "${rotulo}: original '$chave' não confere com a fixture"
    }
}

$antesJson = Ler-Json $Antes 'leitura antes'
$depoisJson = Ler-Json $Depois 'leitura depois'
Confere-Logica $antesJson 'antes'
Confere-Logica $depoisJson 'depois'
Write-Host "OK      dados sintéticos preservados (preferência, sessão e original) antes e depois da atualização"
exit 0
