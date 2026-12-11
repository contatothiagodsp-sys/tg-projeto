# Estudo de Native AOT (Fase 5)

Feito em 2026-12-10 sobre o branch `fase5-agente`. Pergunta: o app pode ser publicado com Native AOT (`PublishAot=true`)
para abrir mais rápido e gastar menos memória (metas de `docs/auditoria-consumo.md`: 80 MB parado, primeira pintura
abaixo de 1,5 s)? Resposta curta: **ainda não**. Os bloqueios são conhecidos e estão listados abaixo, do mais barato ao
mais caro. Este estudo não mudou nada no app; ele diz o que fazer antes de tentar.

## Como foi medido

O Core foi compilado com os analisadores de AOT e de corte ligados:

```powershell
dotnet build src/ThgOptimization.Core/ThgOptimization.Core.csproj -c Release -p:IsAotCompatible=true
```

Resultado: **121 avisos** (58 IL2026, 58 IL3050, 3 IL2050, 2 IL2072). O analisador só enxerga o que as bibliotecas
marcam; o WMI, o TraceEvent e o LibreHardwareMonitor não marcam quase nada e quebram só na hora de rodar. Por isso eles
entram na lista pelo uso no código, não pelo número de avisos.

## Bloqueios

| # | O quê | Onde | Tamanho | Caminho |
|---|---|---|---|---|
| 1 | `System.Text.Json` por reflexão | AppSettings, SettingsBackup, CryptoVault, DiagnosticBundle, SessionTimeline, IntelligenceStore e outros | 60 avisos | Um `JsonSerializerContext` gerado na compilação com os tipos salvos. Barato e sem risco: o formato do arquivo não muda. **Primeiro passo.** |
| 2 | `dynamic` em COM | DriverManager (Windows Update), StartupManager (Agendador de Tarefas), DduCleaner, WindowsCleanup | 56 avisos | Interfaces COM declaradas (`[GeneratedComInterface]` ou CsWin32 para `IUpdateSession`/`ITaskService`). Médio. |
| 3 | WMI (`System.Management`) | 22 arquivos, 60 consultas | sem aviso, quebra ao rodar | Trocar por chamadas nativas, grupo a grupo, como o plano de energia já foi (CsWin32). É o item longo da Fase 5. |
| 4 | TraceEvent (ETW) | FrameMonitor, LatencyTest, PresentationMode, PresentMonTool | sem aviso, usa geração de código | Isolar num processo à parte (o agente Rust já lê ETW) ou trocar por `EnableTraceEx2` direto. |
| 5 | LibreHardwareMonitor | sensores | biblioteca de terceiros, reflexão e WMI por dentro | Sem caminho curto. O agente Rust já cobre parte; o resto fica fora do processo AOT. |
| 6 | `[DllImport]` com marshaling | 216 declarações à mão (teto em `NativeInteropTests`) | funciona com AOT, mas gera código na hora | Migrar para CsWin32 sem marshaling (já começado). Ajuda o AOT e o corte. |

A interface (Avalonia 12) é compatível com AOT desde que use bindings compilados, o que o projeto já faz
(`x:DataType` nas páginas).

## Ordem sugerida

1. JSON com geração na compilação (item 1). Resolve metade dos avisos sem mudar comportamento.
2. COM declarado (item 2).
3. WMI e ETW fora do processo da interface (itens 3 e 4), o que já é a direção do agente.
4. Só então tentar `PublishAot=true` num branch, medindo com o `medir.yml` (que agora compara com a versão fixa 2.4.0
   e mostra as linhas `META` de memória total e primeira pintura).

Nada disso entra numa versão sem o canal beta e o roteiro de teste físico.
