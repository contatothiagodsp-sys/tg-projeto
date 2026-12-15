# Auditoria manual dos sensores

Confere se a leitura funciona de verdade neste PC, sem depender da página de Sensores.
O documento separa os testes atuais sem hardware da validação física. O roteiro antigo que abria a
janela real ficou registrado no fim apenas como histórico e não deve ser executado.

## Testes atuais

Rodam no CI e localmente sem hardware real, sem driver PawnIO e sem privilégio de administrador.

| Nome | Projeto | Pré-requisito | Alcance | Evidência esperada |
| --- | --- | --- | --- | --- |
| `SensorSmokeTests` | `tests/ThgOptimization.Tests` | Nenhum (o caso físico fica na seção de validação física) | Estados da página Sensores (`Status_*`) e texto do diagnóstico (`Diagnostic_text_has_the_four_lines`), com dados simulados | 4 testes aprovados e 1 ignorado com motivo quando `THG_HARDWARE_TESTS` não está definida |
| `SensorRowTests` | `tests/ThgOptimization.Tests` | Nenhum | Formatação de unidades e categorias de `SensorRow` | Todos aprovados |
| `SensorHotPathTests` | `tests/ThgOptimization.Tests` | Nenhum | Seleção de linhas de CPU e GPU na passada única | Todos aprovados |
| `SensorRefreshGateTests` | `tests/ThgOptimization.Tests` | Nenhum | Serialização entre leitura leve e leitura completa | Todos aprovados |
| `SensorResilienceTests` | `tests/ThgOptimization.Tests` | Nenhum | Leitura ausente ou inválida vira Indisponível, resumo de clock e banner de falha do driver | Todos aprovados |
| `HardwarePage_virtualized_ItemsControl_filters_and_updates_sensors_live` | `tests/ThgOptimization.Avalonia.Tests` | Nenhum (Avalonia headless) | Página Meu PC › Sensores com `SensorMonitor` simulado: virtualização, filtro por categoria, busca, atualização ao vivo e chips | Teste headless aprovado |
| `MainWindow_lazy_loads_all_seven_pages_on_demand_and_caches_them` | `tests/ThgOptimization.Avalonia.Tests` | Nenhum (Avalonia headless) | Abertura da `MainWindow` headless, navegação e cache das sete páginas | Teste headless aprovado |

Comandos:

```powershell
dotnet test tests/ThgOptimization.Tests -c Release --filter SensorSmokeTests
dotnet test tests/ThgOptimization.Tests -c Release --filter SensorRowTests
dotnet test tests/ThgOptimization.Tests -c Release --filter SensorHotPathTests
dotnet test tests/ThgOptimization.Tests -c Release --filter SensorRefreshGateTests
dotnet test tests/ThgOptimization.Tests -c Release --filter SensorResilienceTests
dotnet test tests/ThgOptimization.Avalonia.Tests -c Release --filter HardwarePage_virtualized_ItemsControl_filters_and_updates_sensors_live
dotnet test tests/ThgOptimization.Avalonia.Tests -c Release --filter MainWindow_lazy_loads_all_seven_pages_on_demand_and_caches_them
```

## Validação física (separada)

Confere a leitura no hardware real. Rode antes de publicar, com o app real fechado, em um terminal
aberto como administrador:

| Nome | Projeto | Pré-requisito | Alcance | Evidência esperada |
| --- | --- | --- | --- | --- |
| `SensorSmokeTests.Sensor_open_on_this_machine_returns_rows` | `tests/ThgOptimization.Tests` | `THG_HARDWARE_TESTS=1`, administrador e app real fechado | Abre o `SensorMonitor` real, executa `OpenAsync` e `RefreshAsync` e confere `IsOpen` e as linhas | `Rows.Count > 0` e teste aprovado; sem a variável o mesmo teste aparece como ignorado |

```powershell
$env:THG_HARDWARE_TESTS = "1"
dotnet test tests/ThgOptimization.Tests -c Release --filter SensorSmokeTests.Sensor_open_on_this_machine_returns_rows
```

Sem `THG_HARDWARE_TESTS=1`, como no CI, o teste `Sensor_open_on_this_machine_returns_rows` aparece como ignorado.

Checklist:

- [ ] Resultado esperado: `Rows.Count > 0`, com o teste aprovado.
- [ ] Se falhar, o motivo está em `thg.log`, na área `[sensores]`. O arquivo fica em `%ProgramData%\tHgOptimization\users\<SID>`.
- [ ] Ao abrir o app, o `thg.log` tem as duas linhas da abertura:
  - `OpenAsync: X ms, IsOpen=True`
  - `Refresh completo: N linhas, CpuTemp=..., CpuLoad=..., GpuTemp=..., GpuLoad=..., PawnIO=True/True`
- [ ] A página Sensores mostra `N sensores · atualizado HH:mm:ss`.

As páginas que falam com hardware compartilhado com o app aberto (Fans, Telas LCD, Iluminação,
Gargalo, Overlay, RESET MAKER e USB) continuam precisando de teste manual no PC real.

## Estados da página

| Situação | O que aparece |
| --- | --- |
| Hardware ainda em detecção | `Detectando o hardware… (pode levar 5 s)` |
| Detecção terminou sem sensores | `Nenhum sensor encontrado. Clique em RODAR DIAGNÓSTICO.` e o botão |
| Detecção falhou | `Sensores indisponíveis: <motivo>` e o botão |
| Leitura normal | `N sensores · atualizado HH:mm:ss` |

O botão RODAR DIAGNÓSTICO mostra se o PawnIO está instalado e ativo, o diagnóstico da CPU e a versão do LibreHardwareMonitor.

## Histórico (não executar)

O roteiro abaixo é histórico. O teste `MainWindowLiveTests` foi removido do projeto Core; a janela é
hoje exercitada de forma headless em `tests/ThgOptimization.Avalonia.Tests` (ver os testes
`HardwarePage_virtualized_ItemsControl_filters_and_updates_sensors_live` e
`MainWindow_lazy_loads_all_seven_pages_on_demand_and_caches_them`). As variáveis `THG_WINDOW_TEST` e
`THG_RENDER_DIR` não são mais usadas.

> Trecho antigo, só para consulta: mandava executar no projeto Core
> `dotnet test tests/ThgOptimization.Tests -c Release --filter MainWindowLiveTests`, abrindo uma
> janela real por cerca de 1 minuto. Esse filtro não seleciona nenhum teste atual.
