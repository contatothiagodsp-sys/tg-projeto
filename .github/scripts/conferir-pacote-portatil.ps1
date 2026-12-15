[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ZipPath
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Falhar([string]$texto) {
    Write-Host "FALHOU  $texto"
    exit 1
}

if (-not (Test-Path -LiteralPath $ZipPath)) {
    Falhar "ZIP ausente: $ZipPath"
}

try {
    $zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ZipPath).Path)
}
catch {
    Falhar "ZIP invalido: $($_.Exception.Message)"
}

try {
    # So o indice: nomes das entradas, sem extrair nada para o disco.
    $arquivos = @($zip.Entries |
        Where-Object { -not $_.FullName.EndsWith('/') -and -not $_.FullName.EndsWith('\') } |
        ForEach-Object { $_.FullName -replace '\\', '/' })

    $esperados = @('tHgOptimization.exe', 'LEIA-ME.txt')
    foreach ($nome in $esperados) {
        if ($arquivos -notcontains $nome) { Falhar "pacote portatil sem $nome" }
    }
    if ($arquivos -contains 'ThgAgent.exe') {
        Falhar 'pacote portatil nao leva o ThgAgent.exe; o instalador e que leva o agente'
    }
    $extras = @($arquivos | Where-Object { $esperados -notcontains $_ })
    if ($extras.Count -gt 0) {
        Falhar "pacote portatil com arquivo inesperado: $($extras -join ', ')"
    }

    $entradaLeiaMe = $zip.GetEntry('LEIA-ME.txt')
    $leitor = New-Object System.IO.StreamReader($entradaLeiaMe.Open(), [System.Text.Encoding]::UTF8)
    try { $texto = $leitor.ReadToEnd() } finally { $leitor.Dispose() }

    # 'port.*til' cobre "portatil" e "portátil" sem depender da codificacao do .ps1 no Windows PowerShell.
    foreach ($marcador in @('port\S*til', 'ThgAgent', 'NVMe', 'RAM', 'overlay', 'instalador')) {
        if ($texto -notmatch $marcador) {
            Falhar "LEIA-ME sem '$marcador': nao declara o que fica indisponivel sem o agente"
        }
    }

    Write-Host 'OK      indice do ZIP portatil confere: app e LEIA-ME, sem ThgAgent, com as limitacoes declaradas'
    exit 0
}
finally {
    $zip.Dispose()
}
