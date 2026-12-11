# Plano de restauração e modernização (pós 3.1.3)

Levantamento feito em 2026-12-10 sobre a `main` em `4fe1289` (3.1.3). Fontes: `git` (commits `924264c`, `d865db4`, `286e8ae`, `09bd908`), o workflow `medir.yml` (execuções 43257102935 e 48206811355) e o código atual.

## 1. O que aconteceu de verdade

A perda de funções não começou na 3.0.0. Ela aconteceu em três passos, todos em 2026-12-08:

| Hora | Versão | O que mudou |
|---|---|---|
| 12:26 | **2.4.0** | Última versão com a interface completa em WPF (`tHgOptimization.csproj`). |
| 13:28 | **2.5.0** | A release passou a publicar o app Avalonia novo (`AvaloniaApp/`), que tinha 7 páginas e uma fração das funções. O WPF continuou no repositório, mas parou de ser distribuído. **Foi aqui que o usuário perdeu as funções.** |
| 13:45 | 2.5.1 | Ajustes visuais no app Avalonia. |
| ~21:30 | **3.0.0** (`09bd908`) | Apagou o WPF que já não era distribuído: 159 arquivos removidos, **−35.322 / +8.171 linhas**. |
| 22:21 a 22:58 | 3.0.1 e 3.1.0 | Segurança e correções. |

### Composição das 35.322 linhas apagadas

| Bloco | Linhas | Natureza |
|---|---:|---|
| Interface WPF (`MainWindow.xaml` e 45 parciais `MainWindow.*.cs`, gráficos, diálogos) | ~23.000 | Código de tela. A tela nova precisa ser reescrita, não copiada. |
| Motores de teste de GPU e CPU (`GpuBurn`, `GpuGameBench`, `GpuRtBench`, `GameSimBench`, `BenchRenderer`, `ReferenceBenchmarks`) | ~2.600 | **Independentes de WPF**: criam a própria janela Win32 e usam Vortice. Dá para restaurar quase sem mudança. |
| Drivers seriais de terceiros (`Drivers/` CH340, CP210x, FTDI, Arduino: `.inf`, `.sys`, `.dll`) | ~2.200 + binários | Binários de fabricantes dentro do repositório. |
| Testes removidos junto com as telas | ~2.900 | Testes de renderização WPF, `ResourceBudgetTests`, `SchedulerTweakTests` etc. |
| Outros (`NistThreatGuardian`, `SchedulerTweak`, `HowManyFpsClient`, `MakerDrivers`, `GameCatalog`, agente C# antigo) | ~2.000 | Ver decisões abaixo. |

As 8.171 linhas novas são o agente em Rust (~1.900), a infraestrutura de IPC e confiança (`AgentIpc`, `BinaryTrust`, `VerifiedLaunch`), controles Skia (`FanCurveEditorControl`, `FrametimeChartControl`, `SessionTimelineControl`) e testes de segurança.

**Diagnóstico:** o Core (~40 mil linhas) foi quase todo preservado. O que se perdeu foi a **tela** (de ~23 mil para ~3,7 mil linhas) e os **motores de GPU**. Muita coisa existe e está testada no Core, mas ninguém consegue usar.

## 2. Inventário: o que temos, o que perdemos e o que fazer

Legenda: ✅ existe na 3.1.3 · 🟡 parcial · ❌ perdido · **Trazer** · **Não trazer** · **Rever**

### Testes e benchmarks

| Função (2.4.0) | Hoje | Decisão | Por quê |
|---|---|---|---|
| Stress CPU/RAM/GPU configurável (componentes, % de RAM, limites, duração, painel ao vivo, gráfico de 5 min, registro) | 🟡 um botão CPU+RAM, tudo fixo | **Trazer, melhorado** | Veja a seção 3. |
| Validar EXPO/XMP (80% da RAM, 15 min) | ❌ | **Trazer** | Uso real e frequente. |
| Stress de GPU estilo FurMark (`GpuBurn`, D3D11) | ❌ | **Trazer** | Motor intacto no git; falta só o Vortice e a tela. |
| Benchmark de CPU estilo Cinebench (`BenchRenderer`) | ❌ | **Trazer** | Sem dependências. |
| Cena de jogo na GPU (`GpuGameBench`, 1080p/1440p/4K) | ❌ | **Trazer** | Motor intacto. |
| Simulação de jogo na CPU (`GameSimBench`) | ❌ | **Trazer** | Sem dependências. |
| Ray tracing DXR 1.1 (`GpuRtBench`, D3D12 + DXC) | ❌ | **Trazer depois** | Puxa `dxcompiler.dll` (vários MB); entra como componente opcional. |
| Referências medidas (`ReferenceBenchmarks`, comparação com outros PCs) | ❌ | **Trazer** | Dá sentido à nota. |
| Performance Lab A/B com IC 95% (`BenchLabFlow`, `BenchmarkSession`, `BenchmarkReport`) | ❌ sem tela (Core existe) | **Trazer** | É o que prova que um ajuste ajuda. |
| Validador antes × depois, RAM SIMD, disco, DPC/ISR | ✅ | Manter | |
| Carregamento de mapa (parte do `MemoryBench`) | 🟡 | **Trazer** junto com os benchmarks | |

### Overclock e hardware

| Função | Hoje | Decisão | Por quê |
|---|---|---|---|
| OC de GPU NVIDIA (limite de energia, trava de clock, rollback com watchdog) | ❌ sem tela (`OcCore`, `NvidiaGpuProvider`, `GpuOcTransaction`, `OcWatchdog` existem) | **Trazer primeiro** | NVML é oficial e reversível. |
| OC de GPU AMD (ADLX) | ❌ sem tela | **Trazer em seguida** | |
| OC de CPU AMD/Intel (SMU/MSR via PawnIO) | ❌ sem tela | **Rever** | Maior risco. Até ganhar tela com travas, tirar a escrita em SMU/MSR do build. |
| Página GPU-Z (`GpuSpecDb`: chip, shaders, ROPs, TFLOPS) | 🟡 a aba existe, o banco não é usado | **Trazer** | |
| Erros de hardware WHEA (`HardwareErrorMonitor`) | ❌ sem tela | **Trazer** dentro do stress e do OC | |
| Sensores, fans, S.M.A.R.T., energia/bateria, RAM por módulo | ✅ | Manter | Fans voltaram na 3.1.3, ainda sem teste físico. |

### Jogos e Intelligence

| Função | Hoje | Decisão | Por quê |
|---|---|---|---|
| Gargalo ao vivo (`BottleneckAnalyzer`) | 🟡 só a medição com PresentMon | **Trazer** e juntar com o PresentMon | |
| Diagnóstico por sessão, saúde 0–100, relatório HTML (`DiagnosisEngine`, `IntelligenceHtmlReport`) | 🟡 a aba "Histórico inteligente" existe, sem relatório | **Trazer** o relatório e as recomendações | |
| Perfis por jogo com gráfico de tendência | ❌ | **Trazer** | |
| Iniciar jogo e opções da Steam (`GameLauncher`, `Vdf`) | 🟡 a biblioteca lista, mas não abre o jogo | **Trazer** | |
| Perfis pro no driver NVIDIA (`NvDriverProfiles`) | ❌ sem tela | **Trazer** por jogo | |
| Competitivo (`CompetitiveProfiles`, afinidade de IRQ etc.) | ❌ sem tela | **Rever** | Só os itens reversíveis e medidos, dentro de Ajustes › Avançados. |
| FPS estimado em 32 jogos e cliente HowManyFPS | ❌ | **Não trazer** | Tabela envelhece rápido; a API exige credencial paga. O medido (PresentMon) é melhor. |
| Overlay, GAME BOOST, biblioteca, PresentMon, histórico | ✅ | Manter | |
| Exportar frametime em CSV | ❌ | **Trazer** (barato) | |

### Otimizar, rede e relatórios

| Função | Hoje | Decisão | Por quê |
|---|---|---|---|
| Ping de servidores de jogo e comparador de DNS (`NetExtra`) | ❌ sem tela | **Trazer** | Barato e útil. |
| Monitor abaixo da taxa máxima, VRR, HDR (`DisplayTuner`, `VrrDetector`) | ❌ sem tela | **Trazer** dentro do TURBO | |
| Guias X3D, BIOS, RAM, HAGS, timer (`X3dGuardian`, `RamTuningGuide`, `HagsAdvisor`, `TimerMeasurement`) | ❌ sem tela | **Trazer** como "Guias" no TURBO | |
| Relatório exportável HTML/JSON (`ReportBuilder`) e pacote de diagnóstico (`DiagnosticBundle`) | ❌ sem tela | **Trazer** | Essencial para suporte. |
| TURBO, SHIELD, ajustes, limpeza, inicialização, apps, drivers, DDU, restauração | ✅ | Manter | |
| Gráfico de área CPU × GPU (1/5/15 min) no Início | ❌ | **Trazer depois** | Baixa prioridade. |
| `SchedulerTweak` (Win32PrioritySeparation) | ❌ | **Não trazer** | Efeito não comprovado; só volta se o Lab A/B mostrar ganho. |
| `NistThreatGuardian` (varredura de processos, conexões, hosts, persistência) | ❌ | **Não trazer** como estava | É um antivírus caseiro: gera falso positivo e duplica o Defender. A checagem de integridade do próprio tHg e do arquivo hosts pode ir para o SHIELD. |

### Periféricos

| Função | Hoje | Decisão | Por quê |
|---|---|---|---|
| RGB OpenRGB + Lian Li, LCD Studio, USB/COM, fantasmas | ✅ | Manter | LCD voltou na 3.1.3, ainda sem teste físico. |
| Corsair iCUE e Razer Chroma (`CorsairBackend`, `RazerChromaBackend`) | ❌ sem tela | **Rever** | O OpenRGB cobre a maior parte da Corsair; o Razer Chroma vale manter. |
| Drivers seriais embutidos (CH340, CP210x, FTDI, Arduino) | ❌ | **Não trazer** os binários | Redistribuir `.sys` de terceiros traz risco de licença e de cadeia de suprimentos. Se voltar, só diagnóstico e link para o instalador oficial. |

## 3. Teste de estresse: defeitos atuais

1. `StressTester` conta `MemoryErrors`, mas nenhuma tela lê esse número: o teste acha o erro e não avisa.
2. A carga de CPU (`CpuWorker`) não confere os próprios cálculos. Undervolt e Curve Optimizer instáveis costumam errar conta antes de travar; o `GamerAudit` manda usar este teste justamente para isso.
3. Sem leitura de temperatura (PawnIO ausente), o watchdog não corta nada, em silêncio.
4. A tela promete corte a 88 °C na GPU, mas não existe carga na GPU.
5. Carga escalar (`Math.Sin`, `Math.Sqrt`): esquenta menos que uma carga AVX2/FMA.

**Correção:** carga AVX2/FMA com resultado conhecido conferido por núcleo; erros de RAM e de CPU no painel; contagem de WHEA no resultado; recusar (ou exigir confirmação e limitar a 5 min) quando não houver sensor; GPU vinda do `GpuBurn`.

## 4. Desempenho: antes × depois

Mesma máquina do GitHub Actions (Windows Server 2025, 4 núcleos, 16 GB, sem GPU), mesmo script (`medir.yml`), média das rodadas 1 a 3:

| Medida | 2.0.0 (WPF) | 3.0.1 (Avalonia) | Diferença |
|---|---:|---:|---:|
| Janela visível | ~1.150 ms | ~1.455 ms | **+0,3 s (pior)** |
| Memória em uso (WS) | ~262 MB | ~190 MB | **−27%** |
| Memória privada | ~146 MB | ~95 MB | **−35%** |
| CPU parada | ~0,7% | ~1,2% | pior, mas dentro do ruído |
| Tamanho do `.exe` portátil | 211 MB | 122 MB | **−42%** |

**Leitura honesta:**
- A memória caiu e o `.exe` ficou menor, mas boa parte disso é **ter menos função**, não ser mais eficiente. O agente Rust roda em outro processo e não entra nessa conta.
- A janela ficou mais lenta para aparecer, e a CPU parada não melhorou.
- A comparação pega a 2.0.0, não a 2.4.0, e a 3.0.1, não a 3.1.3. Não existe medição da 2.4.0 nem da 3.1.x.
- As metas de `docs/auditoria-consumo.md` (80 MB parado, primeira pintura abaixo de 1,5 s) continuam **não cumpridas**.
- Ninguém mediu o desempenho dentro de jogo (overlay, GAME BOOST) entre as versões.

**Ação:** estender o `medir.yml` para medir também o agente e comparar contra uma versão fixa (2.4.0 compilada do git), não só contra a `latest`.

## 5. Tecnologia: onde estamos e para onde ir

### Interface: manter Avalonia e atualizar para a 12

| Opção | Ganho | Custo e risco | Veredito |
|---|---|---|---|
| **Avalonia 12.x** (hoje 11.2.5) | Correções, desempenho, suporte a .NET 10, manutenção ativa | Mudanças de API entre 11 e 12; bem menor que reescrever | **Recomendado** |
| WinUI 3 / Windows App SDK | Visual nativo do Windows 11 (Mica) | Reescrever a tela de novo; empacotamento mais complicado com app elevado | Não: repetiria a perda da 2.5.0 |
| Tauri / interface web + Rust | Interface moderna em HTML | Reescrever ~40 mil linhas de Core em C# | Não |
| Native AOT no app inteiro | Abertura e memória bem menores | `System.Management` (WMI), `TraceEvent` e partes do LibreHardwareMonitor não são compatíveis | **Meta de longo prazo**, depois de tirar o WMI |

O problema maior não é a biblioteca, é a **arquitetura da tela**: são 8 bindings no projeto todo, `ViewModels.cs` com 108 linhas e a lógica nos code-behind (`OptimizePage` 873 linhas, `MainWindow` 870). Com ViewModels de verdade (CommunityToolkit.Mvvm, que já está no projeto), uma troca de framework no futuro não apaga função, e as telas ganham testes headless.

### Demais peças

| Peça | Hoje | Recomendação |
|---|---|---|
| .NET | 10 (LTS até nov/2028) | Manter. A .NET 11 (nov/2026) é STS: pular e mirar a .NET 12 LTS. |
| `Microsoft.Extensions.DependencyInjection` | 8.0.1 | Subir para 10.x, igual ao runtime. |
| P/Invoke | `DllImport` escrito à mão em muitos arquivos | Migrar aos poucos para **CsWin32** (gerado e conferido). |
| WMI (`System.Management`) | Vários coletores | Trocar por chamadas nativas (o `NativeSystemInfo` já começou). Destrava o AOT. |
| GPU (stress e benchmarks) | Ausente | **Vortice 3.8.x** (.NET 10) num processo separado `ThgBench.exe`: se o driver de vídeo resetar (TDR), a interface não cai. |
| Sensores | LibreHardwareMonitorLib 0.9.6 + PawnIO | Manter; acompanhar a 0.9.7. |
| PresentMon | CLI com CSV | Avaliar a API de serviço do PresentMon para métricas ao vivo sem arquivo. |
| Agente Rust | crate `windows` 0.58; não compila localmente | Subir para a versão atual da crate; usar o alvo `x86_64-pc-windows-msvc` no PC de desenvolvimento. |

### Segurança

| Item | Situação | Ação |
|---|---|---|
| Autenticidade da atualização e assinatura de código | App sem assinatura; o SHA-256 vem da mesma API que entrega o arquivo | **Adiado por decisão do usuário (2026-12-10).** Fica registrado para depois: manifesto assinado com ECDSA P-256 e chave fora do GitHub; certificado pelo SignPath Foundation (grátis para código aberto) ou Certum Open Source. O Azure Artifact Signing aceita pessoa física só nos EUA e no Canadá. Enquanto isso, a proteção da conta do GitHub (2FA com chave física) e a aprovação manual da release são o que segura esse risco. |
| Publicação automática | Push na `main` com versão nova publica a `latest` direto para todos | Ambiente `release` no GitHub com aprovação manual; versão nova passa primeiro pelo canal beta. |
| Dependências | Sem Dependabot, `dotnet list package --vulnerable`, `cargo-deny` nem CodeQL | Adicionar os quatro ao CI. |
| Código privilegiado sem uso | Escrita em SMU/MSR (OC de CPU) vai no binário sem tela | Excluir do build até a tela com travas existir. |
| Cliente do agente | Reconhecido só pelo caminho do `.exe` | Token por sessão entregue ao abrir o agente; validar o tamanho e o formato de cada argumento. |

## 6. Funções novas e melhorias propostas

Nada disto existia na 2.4.0. Cada item já tem lugar numa fase do plano (seção 7).

### Estabilidade e overclock
| Função | O que faz | Base que já existe | Fase |
|---|---|---|---|
| **Teste por núcleo** (estilo CoreCycler) | Carga de uma thread que passa de núcleo em núcleo e confere o resultado. Acha o núcleo que não aguenta o Curve Optimizer, que o teste em todos os núcleos esconde. | `CpuTopologySnapshot`, `RamTuningGuide`, o novo stress verificado | 1 |
| **Relatório de throttling** | Ao fim do stress: quanto tempo a CPU e a GPU cortaram clock e por quê (temperatura, limite de energia PL1/PL2, corrente). | `SensorMonitor`, `NativeCpuSensors` | 1 |
| **Teste de VRAM** | Compute shader grava e confere a memória da placa de vídeo, como o OCCT. Valida OC de memória da GPU. | Vortice (Fase 1) | 3 |
| **"Por que meu PC travou?"** | Lê o evento 41 (desligamento inesperado), BugCheck, minidumps e WHEA e explica em português a causa provável, com ligação ao último OC ou driver. | `HardwareErrorMonitor`, `UpdateRegression` | 2 |
| **Presets de duração** | Rápido (10 min), padrão (30 min) e noturno (2 h), com resumo pronto ao acordar. | — | 1 |

### Jogos e medição
| Função | O que faz | Base que já existe | Fase |
|---|---|---|---|
| **Latência do clique à tela** | O PresentMon 2.x mede a latência do input até a imagem. Mostrar no overlay e no histórico, e comparar antes e depois do GAME BOOST. | `PresentMonTool`, `PresentMonMetrics` | 2 |
| **Verificação depois de atualizar driver** | Ao detectar driver de vídeo ou Windows novo, oferece rodar o validador rápido e um teste de jogo de 30 s, e compara com a medição anterior. | `UpdateRegression`, `QuickSystemValidator` | 2 |
| **Cartão para compartilhar** | Imagem com a nota do benchmark e o PC (como o botão COMPARTILHAR da 2.4.0). | `ReportBuilder`, Skia | 1 |
| **Comparar com PCs iguais** | Nota do usuário ao lado da referência da mesma CPU e GPU, para mostrar se o PC está rendendo o esperado. | `ReferenceBenchmarks` (a restaurar) | 1 |

### Uso no dia a dia
| Função | O que faz | Base que já existe | Fase |
|---|---|---|---|
| **Alertas em segundo plano** | Temperatura alta, disco com S.M.A.R.T. piorando, bateria gasta. Estava em "Próximas ideias" desde a 1.x. | `SensorMonitor`, `DiskHealth`, `BatteryInfo`, `ToastWindow` | 4 |
| **Assistente da primeira abertura** | Três perguntas (uso, CPU X3D?, quer OC?) e já mostra o TURBO e o validador antes × depois. | `GamerAudit`, `QuickSystemValidator` | 4 |
| **Backup das configurações** | Exportar e importar ajustes, perfis de fan, RGB e LCD para levar a outro PC ou depois de formatar. | `CryptoVault`, `AppSettings` | 4 |
| **Menu da bandeja completo** | GAME BOOST, limpar RAM, overlay e perfil de fan sem abrir a janela. | `TrayIcon` | 4 |

### Melhorias de qualidade
- Restaurar os testes de orçamento de recursos (`ResourceBudgetTests`, apagado na 3.0.0) e fazer o CI falhar se a memória parada passar de um limite.
- O `medir.yml` passa a medir também o agente e a comparar com uma versão fixa (2.4.0 compilada do git).
- Cada função restaurada entra com o seu ViewModel e com teste headless: na próxima troca de tecnologia, nada some sem um teste quebrar.
- Uma lista em `docs/` de todas as funções e a tela onde estão, conferida por teste (o `SearchCatalog` do `Ctrl+K` aponta para cada uma). Isso pega a próxima perda antes da release.

## 7. Plano de execução

Regra que vale para todas as fases: **nada vai para a `latest` sem passar pelo canal beta e pelo roteiro no PC real.** Depois da 2.4.0 saíram oito versões (2.5.0 a 3.1.3) em cerca de 27 horas, e nenhuma foi aberta num PC real.

Exceção decidida pelo dono em 2026-12-11: a 3.2.0 saiu direto na estável, aprovada pela API sem revisão manual, com validação em produção pelo docs/roteiro-validacao-3.2.0.md.

### Fase 0: agora (1 a 2 dias)
- [x] Corrigir os 5 defeitos do stress (seção 3) no `StressTester` e na `BenchPage`, com testes (`StressTesterTests`). Entraram também os presets de 10 min, 30 min e 2 h.
- [x] CI: Dependabot, `dotnet list package --vulnerable`, `cargo-deny`, CodeQL (`seguranca.yml`, `dependabot.yml`, `agent-rs/deny.toml`).
- [x] Job `aprovacao` com `environment: release` no `publicar.yml`. Ambiente `release` configurado em 2026-12-10: revisor obrigatório `contatothiagodsp-sys`, aceito só na `main` e em tags `v*`.
- [x] Lista de funções × telas conferida por teste (`FeatureCatalogTests`), e `ResourceBudgetTests` de volta.
- [ ] Rodar o `docs/roteiro-validacao-3.1.3.md` no PC real (depende do usuário).

### Fase 1: Testes completos (3.2.0, ~1 semana)
Feito em 2026-12-10, sem subir a versão (continua 3.1.3 até o pedido de publicar):
- [x] Projeto `ThgOptimization.Bench` com Vortice 3.8.3 (só Direct3D 11). Roda como processo separado do próprio exe (`tHgOptimization.exe --bench-worker`), sem um segundo exe: o portátil continua um arquivo só. Fala por linhas `THG {json}` e para com `stop`; a queda do processo vira REPROVADO.
- [x] Restaurados `GpuBurn`, `GpuGameBench` (no projeto Bench), `BenchRenderer`, `GameSimBench` e `ReferenceBenchmarks` (no Core). `GpuRtBench` (D3D12 + DXC) ficou de fora.
- [x] Tela de Stress: CPU, RAM (30 a 75%), GPU (resolução e intensidade), duração, linha ao vivo, gráfico de temperatura da CPU e da GPU, registro, resumo, Validar EXPO/XMP e WHEA. Limites fixos (95 °C na CPU, 88 °C na GPU): ainda não dá para mudar.
- [x] Tela de Benchmarks: render de CPU multi e single, CPU de jogo, cena de GPU (1080p e 1440p), com histórico, comparação com a anterior e a melhor, referência de PCs iguais e cartão. RAM e disco entram no histórico pela aba Ferramentas. Teste de carregamento não entrou.
- [x] `StressViewModel` e `BenchViewModel` com testes sem janela; a página só troca abas e roda as ferramentas antigas.
- [x] Novas: teste por núcleo (`PerCoreTest`), relatório de throttling (`ThrottleAnalyzer`, com o clock da CPU agora no `SensorMonitor`), presets de duração, cartão PNG (`ShareCard`, em Imagens), comparação com PCs iguais.
- [ ] Rodar no PC real: stress com GPU, cena de jogo, teste por núcleo e o cartão. Só a cena e o stress de GPU rodaram aqui, pelos testes com `THG_GPU_LIVE=1`.

### Fase 2: Medir e diagnosticar (3.3.0, ~1 semana)
Feito em 2026-12-10, sem subir a versão:
- [x] Performance Lab A/B (`BenchLabFlow`) com tela em `Jogos › Medir e comparar`. As capturas são do PresentMon (30 s, frame a frame), viram `BenchmarkSession` por `GameLab.Session` e passam pelo `FrameTimeStatistics`. O fluxo antigo de "testar um ajuste" (`LabTweakRun`, reverter o ajuste sozinho) não voltou: A e B são feitos à mão.
- [x] Gargalo ao vivo (1 leitura/s, `BottleneckSession`) com distribuição e CSV, na mesma aba da medição do PresentMon.
- [x] Relatório HTML do Intelligence (só a última sessão analisada desde que o app abriu), tendência do 1% low por jogo (`GameTrend`) com gráfico e recomendações de cada sessão.
- [x] Relatório do sistema (`ReportBuilder.Save`) e pacote de diagnóstico, em `Testes › Diagnóstico`.
- [x] Iniciar jogo pela biblioteca (`GameLaunchViewModel` + `GameLauncher`). Na Steam a linha de argumentos é mostrada para colar nas Opções de inicialização: o app não escreve no `localconfig.vdf`, que o Steam sobrescreve.
- [x] Novas: latência do clique à tela (`GameLab.LatencyText`, marcadores Reflex quando o jogo tem), "Por que meu PC travou?" (`CrashDoctor`: eventos 41, 6008, 1001, WHEA, TDR e minidumps) e verificação depois de atualizar o driver (`DriverCheck`, referência em `DriverBaseline`).
- [ ] Rodar no PC real: medição e Lab A/B num jogo, gargalo ao vivo, Jogar… por uma loja que não seja a Steam, Analisar travamentos num PC que já caiu.

### Fase 3: Overclock com travas (3.4.0, ~1 a 2 semanas)
Feito em 2026-12-10, sem subir a versão. Tela em `Testes › Overclock` (`OcViewModel`):
- [x] OC de GPU NVIDIA (NVML): energia e teto por `GpuOcTransaction` (tudo ou nada, lê de volta), aceite de risco por placa (`OcRisk`), "manter?" em 20 s que volta sozinho, `OcWatchdog` armado a cada ajuste, 5 perfis e o perfil 1 ao abrir (cancelado por `OcWatchdog.BlockReason`). Verificador de estabilidade sobre o `StressTester` + burn no worker + WHEA/TDR; se falhar, a GPU volta ao padrão e o resultado entra em `BenchRecords` ("oc").
- [~] Offset de clock NVIDIA (NVML) e AMD (ADLX) com `OcRollbackWatchdog`, **em beta por escolha do usuário**: `OcGate.GpuBetaOptIn` (dos settings `OcGpuOffsetBeta`) abre só `NvidiaGpu`/`AmdGpu` em `OcGate.Block(isSimulated, vendor)`; `RealHardwareEnabled` continua `false` e a CPU fechada. Desligar o beta desfaz antes de travar (com a trava fechada nem a volta grava). Risco conhecido: a linha de base do provedor vive só na memória; se o app cair com offset AMD aplicado, a volta é pelo Adrenalin. Sair do beta depois dos critérios de `OcGate.PendingCriteria`.
- [x] OC de CPU continua fora: só o guia da BIOS (`OcBiosGuide`) e o `OcSetupAdvisor`.
- [x] Nova: teste de VRAM (`VramTest`, modo `vram` do `--bench-worker`): compute shader que grava e confere blocos de 128 MB, padrão por endereço e passada, invertido a cada passada. Rodou aqui numa RX 9070 XT: 6,25 GB, 450 passadas em 10 s, 0 erros.
- [ ] Rodar no PC real: energia/teto numa NVIDIA (aplicar, deixar o "manter?" expirar, reset, perfil ao abrir), verificador até o fim, e o vigia depois de uma queda de verdade.

### Fase 4: Ajustes e rede (3.5.0)
- [x] Ping de servidores e comparador de DNS.
- [x] TURBO com monitor/VRR/HDR, guias X3D/BIOS/RAM/HAGS/timer.
- [x] Perfis do driver NVIDIA por jogo; Competitivo revisado.
- [x] Página GPU-Z com `GpuSpecDb`; Razer Chroma. Ficha de outra placa na aba Placa de vídeo; Razer entra na busca de RGB (só com o Synapse aberto).
- [x] Novas: alertas em segundo plano, assistente da primeira abertura, backup das configurações, menu da bandeja completo. Assistente só em instalação nova; o "modo avançado" ficou de fora porque não esconde nada hoje.

### Fase 5: Modernização (3.2.0)
- [x] Avalonia 12.x e DI 10.x. Avalonia 12.2.1, SkiaSharp 3.119, HarfBuzz, DI 10.0.16; testes de tela em xUnit 3. Janela maximizada sem conferência visual.
- [x] ViewModel em todas as páginas; code-behind só para o que é visual. Feito: Otimizar inteiro (`TweaksViewModel`, `AuditViewModel` para TURBO e SHIELD, `MaintenanceViewModel`, `DduViewModel`, `RecoveryViewModel`), Rede, OC, Bench, Diagnóstico, Competitivo e TURBO extras, Jogos (`GamesViewModel`), Meu PC (`HardwareInfoViewModel` e filtros de sensores no `HardwareViewModel`), Configurações (`SettingsViewModel`) e Painel (`DashViewModel`), com testes sem janela.
- [x] CsWin32 no lugar dos `DllImport` manuais; WMI concentrado em `Infrastructure/Wmi.cs` e dados básicos por fonte nativa. Teto reduzido de 216 para 127 declarações à mão em `NativeInteropTests` (126 em uso após remoção do `GlobalMemoryStatusEx` duplicado em `StressTester`). Ficaram à mão apenas: funções não documentadas da `ntdll.dll`, NVML, ADLX/OC/DXGI, `GetProcessDefaultCpuSets` e estruturas com empacotamento diferente em x86/x64 (`APPBARDATA`, `SHQUERYRBINFO`, `SetupDi*` com `SP_DEVICE_INTERFACE_DATA`/`SP_DEVINFO_DATA`, e `PInvoke005` em `AnyCPU`). Fabricante e modelo do PC, BIOS, placa-mãe, processador (nome, clock `~MHz`, núcleos/threads via `GetLogicalProcessorInformationEx`), memória (`GlobalMemoryStatusEx`) e tempo ligado (`Environment.TickCount64`) vêm de fonte nativa; o nome do Windows mantém a correção de build no `ReadOsInfo` e fallback WMI. O WMI ficou centralizado em `Infrastructure/Wmi.cs` (com tempo limite de 10 s, descarte imediato e captura sem derrubar o app) apenas onde não há API nativa equivalente: vídeo (`Win32_VideoController`), dispositivos/drivers (`Win32_PnPEntity`, `Win32_PnPSignedDriver`, `Win32_DeviceMemoryAddress`), discos/storage (`Win32_DiskDrive`, `MSFT_PhysicalDisk`, `MSFT_StorageReliabilityCounter`, `MSFT_Partition`, `MSStorageDriver_FailurePredictStatus`, `Win32_DiskDriveToDiskPartition`, `Win32_LogicalDiskToPartition`), memória física (`Win32_PhysicalMemory`, `Win32_PhysicalMemoryArray`), segurança (`Win32_DeviceGuard`, `MSFT_MpComputerStatus`, `MSFT_MpPreference`, `AntiVirusProduct`/`FirewallProduct`, `Win32_EncryptableVolume`, `Win32_Tpm`, `Win32_ShadowStorage`, `Win32_Share`, `Win32_UserAccount`), energia/sistema (`Win32_PageFileUsage`, `Win32_SystemEnclosure`, `Win32_Battery`, `root\WMI` de bateria, `Win32_PowerPlan`, `PS_MMAgent`, `Win32_PerfFormattedData_Counters_ProcessorInformation`, `Win32_NetworkAdapter`, `Win32_USBController`, `MSFT_NetAdapter`, `MSFT_NetAdapterAdvancedPropertySettingData`) e fallbacks (`Win32_OperatingSystem`, `Win32_Processor`, `Win32_BaseBoard`, `Win32_BIOS`, `Win32_ComputerSystem`).
- [x] Token por sessão no agente; crate `windows` atualizada. Feito: `windows` 0.62.2 e validação de formato e tamanho de cada argumento. Token ficou de fora por decisão: quem ele barraria é um programa do mesmo usuário, que lê o arquivo do token ou a memória do app; não soma à conferência do caminho do cliente.
- [x] Estudo de Native AOT: `docs/estudo-native-aot.md` (121 avisos no Core; JSON por reflexão e `dynamic` em COM são os primeiros passos; WMI, TraceEvent e LibreHardwareMonitor seguem bloqueando).
- [x] `medir.yml` medindo o agente (memória do ThgAgent somada ao app) e comparando com a 2.4.0 compilada do git; linhas `META` contra 80 MB e 1,5 s. O app passa a registrar a "Primeira pintura", que o script procurava e nunca existia.

## 8. Pendências de desempenho (medidas na 3.2.0)

Medição feita no `medir.yml` em 2026-12-11 (máquina do GitHub Actions sem GPU: Windows Server 2025, 4 núcleos, 16 GB RAM; execuções `48719706437` e `48724771418`).

- [x] **Cache do Skia.** `Program.cs` passou a limitar `SKGraphics.SetResourceCacheTotalByteLimit(12 * 1024 * 1024)` (era `32.0 MB`) e `SkiaOptions.MaxGpuResourceSizeBytes = 16 * 1024 * 1024` (o Avalonia 12.2.1 possui a propriedade), e `MainWindow` registra o uso na linha `[memória]`. Medido no CI (software, sem GPU): `cache Skia=0.0/12.0 MB`, `fontes Skia=0.1–0.2 MB` (antes `0.0/32.0 MB`), memória privada `109 MB` (igual à `BASE` `94dc4b4`). **Fica para conferir no PC real** o efeito de `MaxGpuResourceSizeBytes` com placa de vídeo dedicada (o CI não tem GPU).
- [x] **Memória na abertura e `ThgOptimization.Bench`.** Confirmado no retrato `[memória]` que `ThgOptimization.Bench` deixou de carregar na abertura após `8beb0f2` (84 montagens .NET vs 85 antes). Investigação de módulos nativos: `SHELL32.dll` (7,3 MB) e `windows.storage.dll` (8,4 MB) entram cedo por `Environment.GetFolderPath` (`SHGetKnownFolderPath` em `SecureFolder`/`AppSettings`/`AppLog`), e `explorerframe.dll` (2,7 MB) pela bandeja (`TrayIcon` / Shell) e diálogos do Avalonia. A tentativa `800bc04` de adiar bandeja (1,5 s), alertas, timer e carga de hardware para após a primeira pintura não reduziu a memória aos 55 s (`102 MB` vs `100 MB` em `08e0924`) e elevou a média da primeira pintura em `+110 ms` (`2321 ms` vs `2211 ms` na execução `48719706437`), sendo revertida em `443cb1a`. Na medição final (`48724771418`), `novo` (`443cb1a`) fechou em `109 MB` (`+1 MB` sobre a `3.1.3` = `108 MB`; `BASE` `94dc4b4` = `109 MB`; `2a` `7f5bbec` = `110 MB`; `2b` `08e0924` = `109 MB`; `fixa` `2.4.0` = `91 MB`).
- [x] **Primeira pintura.** No CI (sem GPU), a média final ficou em `1648 ms` (`novo` `443cb1a`), praticamente igual à `BASE` `94dc4b4` (`1641 ms`; `2a` `1652 ms`, `2b` `1674 ms`; `2.4.0` `1445 ms`), com `janela=1273 ms` (vs `1291 ms` na `BASE`, `1155 ms` na `3.1.3`). Comparação e registro da primeira pintura com GPU real ficam no roteiro de validação do PC real (`docs/roteiro-validacao-3.2.0.md`).
