[CmdletBinding()]
param(
    [string]$PastaResultados = 'TestResults',
    [string]$Esperados = 'testes.trx,avaliacao-ui.trx'
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

if ([System.IO.Path]::IsPathRooted($PastaResultados)) {
    $pasta = $PastaResultados
} else {
    $pasta = Join-Path (Get-Location).Path $PastaResultados
}

# Mesma enumeração do publicar.yml: todos os .trx gerados, sem cortar no primeiro.
$trxs = @()
if (Test-Path -LiteralPath $pasta) {
    $trxs = @(Get-ChildItem -LiteralPath $pasta -Recurse -Filter *.trx -File -ErrorAction SilentlyContinue | Sort-Object -Property Name)
}

if ($trxs.Count -eq 0) {
    Write-Host "Sem resultado de testes."
} else {
    foreach ($trx in $trxs) {
        [xml]$x = Get-Content -LiteralPath $trx.FullName
        $c = $x.TestRun.ResultSummary.Counters
        Write-Host "TESTES [$($trx.Name)] total=$($c.total) executados=$($c.executed) aprovados=$($c.passed) reprovados=$($c.failed) ignorados=$([int]$c.total - [int]$c.executed)"
        foreach ($t in @($x.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -ne 'Passed' })) {
            Write-Host "NAO-APROVADO [$($trx.Name) / $($t.outcome)] $($t.testName)"
        }
    }
}

# Relatório esperado que não foi gerado aparece separado de "nenhum resultado".
foreach ($nome in @($Esperados -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
    if (-not (@($trxs | Where-Object { $_.Name -eq $nome }).Count -gt 0)) {
        Write-Host "RELATORIO-AUSENTE [$nome]"
    }
}
exit 0
