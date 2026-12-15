<#
.SYNOPSIS
    Executa o autoteste noturno do tHg Optimization e guarda o resultado numa pasta datada.

.DESCRIPTION
    Roda o modo leitura da linha de comando:
        tHgOptimization.exe --autoteste <pasta-da-execucao>\autoteste.json
    e grava também o resumo em texto em autoteste.txt.

    Se THG_HARDWARE_TESTS=1 e/ou THG_GPU_LIVE=1 estiverem definidas no ambiente, roda também os testes de hardware
    correspondentes do projeto ThgOptimization.Tests, guardando um resumo sem dados pessoais em testes-hardware.txt.

    A pasta padrão de resultados é %LOCALAPPDATA%\tHgOptimization\autoteste-noturno\<data-hora>\.
    Este script NÃO registra tarefa agendada.

.PARAMETER Executavel
    Caminho do tHgOptimization.exe. Sem ele, procura em dist\, no build Release e na instalação padrão.

.PARAMETER PastaResultados
    Pasta raiz onde as pastas datadas serão criadas.

.PARAMETER ProjetoTestes
    Caminho do ThgOptimization.Tests.csproj. Sem ele, usa tests\ThgOptimization.Tests no repositório.
#>
[CmdletBinding()]
param(
    [string]$Executavel,
    [string]$PastaResultados,
    [string]$ProjetoTestes
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$OutputEncoding = [System.Text.Encoding]::UTF8

$utf8SemBom = New-Object System.Text.UTF8Encoding($false)
$raizRepo = Split-Path -Parent $PSScriptRoot

function Executar-Processo {
    param(
        [string]$Arquivo,
        [string]$Argumentos
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $Arquivo
    $psi.Arguments = $Argumentos
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)

    $processo = New-Object System.Diagnostics.Process
    $processo.StartInfo = $psi
    [void]$processo.Start()
    $saida = $processo.StandardOutput.ReadToEndAsync()
    $erro = $processo.StandardError.ReadToEndAsync()
    $processo.WaitForExit()
    $resultado = [pscustomobject]@{
        Codigo = $processo.ExitCode
        Saida = $saida.Result
        Erro = $erro.Result
    }
    $processo.Dispose()
    return $resultado
}

function Limpar-Dado-Pessoal {
    param([string]$Texto)

    if ([string]::IsNullOrEmpty($Texto)) { return $Texto }
    $limpo = $Texto
    $perfis = @(
        [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::ApplicationData)
    )
    foreach ($perfil in ($perfis | Sort-Object Length -Descending)) {
        if (-not [string]::IsNullOrWhiteSpace($perfil)) {
            $limpo = [regex]::Replace($limpo, [regex]::Escape($perfil), '%PERFIL%', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
        }
    }
    $limpo = [regex]::Replace($limpo, '%PERFIL%(?:[\\/][^\s"''<>|]*)*', '%PERFIL%', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $limpo = [regex]::Replace($limpo, '(?i)(?:\\\\\?\\)?[A-Za-z]:[\\/]Users[\\/][^\\/\s"''<>|]+(?:[\\/][^\s"''<>|]*)?', '%PERFIL%')
    return $limpo
}

function Encontrar-Executavel {
    param(
        [string]$Informado,
        [string]$Raiz
    )

    if (-not [string]::IsNullOrWhiteSpace($Informado)) {
        if (-not (Test-Path -LiteralPath $Informado -PathType Leaf)) {
            throw "Executável não encontrado: $Informado"
        }
        return (Resolve-Path -LiteralPath $Informado).Path
    }

    $candidatos = @(
        (Join-Path $Raiz 'dist\tHgOptimization.exe'),
        (Join-Path $Raiz 'src\ThgOptimization.Avalonia\bin\Release\net10.0-windows\tHgOptimization.exe')
    )
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidatos += (Join-Path $env:ProgramFiles 'tHg Optimization\tHgOptimization.exe')
    }
    if (-not [string]::IsNullOrWhiteSpace(${env:ProgramFiles(x86)})) {
        $candidatos += (Join-Path ${env:ProgramFiles(x86)} 'tHg Optimization\tHgOptimization.exe')
    }

    foreach ($candidato in $candidatos) {
        if (Test-Path -LiteralPath $candidato -PathType Leaf) {
            return (Resolve-Path -LiteralPath $candidato).Path
        }
    }

    throw 'tHgOptimization.exe não encontrado. Informe o caminho com -Executavel.'
}

try {
    $exe = Encontrar-Executavel -Informado $Executavel -Raiz $raizRepo
} catch {
    Write-Host (Limpar-Dado-Pessoal $_.Exception.Message)
    exit 1
}

$agora = Get-Date
if ([string]::IsNullOrWhiteSpace($PastaResultados)) {
    $base = $env:LOCALAPPDATA
    if ([string]::IsNullOrWhiteSpace($base)) {
        $base = [System.IO.Path]::GetTempPath()
    }
    $PastaResultados = Join-Path (Join-Path $base 'tHgOptimization') 'autoteste-noturno'
}

$nomePasta = $agora.ToString('yyyy-MM-dd_HH-mm-ss')
$pastaExecucao = Join-Path $PastaResultados $nomePasta
if (Test-Path -LiteralPath $pastaExecucao) {
    $pastaExecucao = Join-Path $PastaResultados ($nomePasta + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 4))
}
New-Item -ItemType Directory -Path $pastaExecucao -Force | Out-Null

$falhas = 0
$resumo = New-Object System.Collections.Generic.List[string]
$resumo.Add('Autoteste noturno — tHg Optimization')
$resumo.Add('Data: ' + $agora.ToString('yyyy-MM-dd HH:mm:ss'))
$versaoExe = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
$resumo.Add('Aplicativo: tHgOptimization.exe ' + $versaoExe)

Write-Host '== Autoteste (modo leitura) =='
$arquivoJson = Join-Path $pastaExecucao 'autoteste.json'
$arquivoTexto = Join-Path $pastaExecucao 'autoteste.txt'
$resultadoAuto = Executar-Processo -Arquivo $exe -Argumentos ('--autoteste "' + $arquivoJson + '"')

$textoAuto = (Limpar-Dado-Pessoal $resultadoAuto.Saida).TrimEnd()
if (-not [string]::IsNullOrWhiteSpace($resultadoAuto.Erro)) {
    if ($textoAuto.Length -gt 0) { $textoAuto += [Environment]::NewLine }
    $textoAuto += (Limpar-Dado-Pessoal $resultadoAuto.Erro).TrimEnd()
}
if ($textoAuto.Length -gt 0) { Write-Host $textoAuto }
[System.IO.File]::WriteAllText($arquivoTexto, $textoAuto + [Environment]::NewLine, $utf8SemBom)

$jsonGerado = Test-Path -LiteralPath $arquivoJson -PathType Leaf
if ($resultadoAuto.Codigo -eq 0 -and $jsonGerado) {
    $resumo.Add('Autoteste: sem falhas (código 0).')
} else {
    $falhas++
    if ($jsonGerado) {
        $resumo.Add("Autoteste: falhou (código $($resultadoAuto.Codigo)).")
    } else {
        $resumo.Add("Autoteste: falhou (código $($resultadoAuto.Codigo)); autoteste.json não foi gerado.")
    }
    Write-Host "O autoteste terminou com código $($resultadoAuto.Codigo)."
}

$filtros = @()
$variaveisAtivas = @()
$valorHardware = [Environment]::GetEnvironmentVariable('THG_HARDWARE_TESTS')
$valorGpu = [Environment]::GetEnvironmentVariable('THG_GPU_LIVE')

if ($valorHardware -eq '1') {
    $filtros += 'FullyQualifiedName~SensorSmokeTests.Sensor_open_on_this_machine_returns_rows'
    $variaveisAtivas += 'THG_HARDWARE_TESTS=1'
} elseif (-not [string]::IsNullOrWhiteSpace($valorHardware)) {
    Write-Host "THG_HARDWARE_TESTS está definida como '$valorHardware'; os testes exigem o valor 1 e não serão executados."
}

if ($valorGpu -eq '1') {
    $filtros += 'FullyQualifiedName~GpuWorkerProtocolTests.Cena_de_jogo_real_roda_em_outro_processo'
    $filtros += 'FullyQualifiedName~GpuWorkerProtocolTests.Stress_de_gpu_real_para_com_stop'
    $variaveisAtivas += 'THG_GPU_LIVE=1'
} elseif (-not [string]::IsNullOrWhiteSpace($valorGpu)) {
    Write-Host "THG_GPU_LIVE está definida como '$valorGpu'; os testes exigem o valor 1 e não serão executados."
}

if ($filtros.Count -eq 0) {
    $resumo.Add('Testes de hardware: não executados (defina THG_HARDWARE_TESTS=1 e/ou THG_GPU_LIVE=1 para rodar).')
} else {
    Write-Host ('== Testes de hardware (' + ($variaveisAtivas -join ', ') + ') ==')
    if ([string]::IsNullOrWhiteSpace($ProjetoTestes)) {
        $ProjetoTestes = Join-Path $raizRepo 'tests\ThgOptimization.Tests\ThgOptimization.Tests.csproj'
    }

    $arquivoHardware = Join-Path $pastaExecucao 'testes-hardware.txt'
    $linhasHardware = New-Object System.Collections.Generic.List[string]
    $linhasHardware.Add('Testes de hardware — tHg Optimization')
    $linhasHardware.Add('Data: ' + $agora.ToString('yyyy-MM-dd HH:mm:ss'))
    $linhasHardware.Add('Variáveis ativas: ' + ($variaveisAtivas -join ', '))

    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    $projetoExiste = Test-Path -LiteralPath $ProjetoTestes -PathType Leaf
    if (-not $projetoExiste) {
        $falhas++
        Write-Host 'Projeto de testes não encontrado.'
        $linhasHardware.Add('Resultado: falhou (projeto de testes não encontrado).')
        $resumo.Add('Testes de hardware: falhou (projeto de testes não encontrado).')
        [System.IO.File]::WriteAllText($arquivoHardware, (($linhasHardware -join [Environment]::NewLine) + [Environment]::NewLine), $utf8SemBom)
    } elseif ($null -eq $dotnet) {
        $falhas++
        Write-Host 'dotnet não encontrado no PATH.'
        $linhasHardware.Add('Resultado: falhou (dotnet não encontrado no PATH).')
        $resumo.Add('Testes de hardware: falhou (dotnet não encontrado no PATH).')
        [System.IO.File]::WriteAllText($arquivoHardware, (($linhasHardware -join [Environment]::NewLine) + [Environment]::NewLine), $utf8SemBom)
    } else {
        $pastaTemp = Join-Path ([System.IO.Path]::GetTempPath()) ('thg-autoteste-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $pastaTemp -Force | Out-Null
        try {
            $filtro = $filtros -join '|'
            $argumentosDotnet = 'test "{0}" -c Release -nologo --filter "{1}" --logger "trx;LogFileName=hardware.trx" --results-directory "{2}"' -f $ProjetoTestes, $filtro, $pastaTemp
            $resultadoTestes = Executar-Processo -Arquivo $dotnet.Source -Argumentos $argumentosDotnet
            if (-not [string]::IsNullOrWhiteSpace($resultadoTestes.Saida)) {
                Write-Host (Limpar-Dado-Pessoal $resultadoTestes.Saida).TrimEnd()
            }
            if (-not [string]::IsNullOrWhiteSpace($resultadoTestes.Erro)) {
                Write-Host (Limpar-Dado-Pessoal $resultadoTestes.Erro).TrimEnd()
            }

            $trx = @(Get-ChildItem -LiteralPath $pastaTemp -Filter '*.trx' -Recurse -File -ErrorAction SilentlyContinue | Select-Object -First 1)
            $totalTestes = -1
            if ($trx.Count -gt 0) {
                [xml]$xml = Get-Content -LiteralPath $trx[0].FullName -Raw -Encoding UTF8
                $contadores = $xml.TestRun.ResultSummary.Counters
                if ($null -ne $contadores) {
                    $totalTestes = [int]$contadores.total
                    $linhasHardware.Add("Resumo: total=$($contadores.total) executados=$($contadores.executed) aprovados=$($contadores.passed) falharam=$($contadores.failed) ignorados=$([int]$contadores.total - [int]$contadores.executed)")
                }
                foreach ($teste in @($xml.TestRun.Results.UnitTestResult)) {
                    $situacao = switch ($teste.outcome) {
                        'Passed' { 'ok' }
                        'Failed' { 'falhou' }
                        default { 'ignorado' }
                    }
                    $linhasHardware.Add("[$situacao] $($teste.testName)")
                }
            } else {
                $linhasHardware.Add('O dotnet test não gerou o arquivo de resultado TRX.')
            }

            $okTestes = ($resultadoTestes.Codigo -eq 0) -and ($totalTestes -gt 0)
            if ($resultadoTestes.Codigo -ne 0) {
                $falhas++
                $linhasHardware.Add("Resultado: falhou (código $($resultadoTestes.Codigo)).")
                $resumo.Add("Testes de hardware: falhou (código $($resultadoTestes.Codigo)) — testes-hardware.txt.")
            } elseif ($totalTestes -eq 0) {
                $falhas++
                $linhasHardware.Add('Resultado: falhou (nenhum teste de hardware foi executado).')
                $resumo.Add('Testes de hardware: falhou (nenhum teste foi executado) — testes-hardware.txt.')
            } elseif (-not $okTestes) {
                $falhas++
                $linhasHardware.Add('Resultado: falhou (sem resumo de testes).')
                $resumo.Add('Testes de hardware: falhou (sem resumo de testes) — testes-hardware.txt.')
            } else {
                $linhasHardware.Add('Resultado: sem falhas (código 0).')
                $resumo.Add('Testes de hardware: sem falhas (código 0) — testes-hardware.txt.')
            }
        } finally {
            Remove-Item -LiteralPath $pastaTemp -Recurse -Force -ErrorAction SilentlyContinue
        }
        [System.IO.File]::WriteAllText($arquivoHardware, (($linhasHardware -join [Environment]::NewLine) + [Environment]::NewLine), $utf8SemBom)
    }
}

if ($falhas -gt 0) {
    $resumo.Add("Resultado geral: $falhas etapa(s) com falha.")
} else {
    $resumo.Add('Resultado geral: sem falhas.')
}
[System.IO.File]::WriteAllText((Join-Path $pastaExecucao 'resumo.txt'), (($resumo -join [Environment]::NewLine) + [Environment]::NewLine), $utf8SemBom)

Write-Host ''
foreach ($linha in $resumo) { Write-Host $linha }
$pastaExibicao = $pastaExecucao
$appDataLocal = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if (-not [string]::IsNullOrWhiteSpace($appDataLocal) -and $pastaExibicao.StartsWith($appDataLocal, [System.StringComparison]::OrdinalIgnoreCase)) {
    $pastaExibicao = '%LOCALAPPDATA%' + $pastaExibicao.Substring($appDataLocal.Length)
}
Write-Host ('Resultado salvo em: ' + (Limpar-Dado-Pessoal $pastaExibicao))

if ($falhas -gt 0) { exit 1 }
exit 0
