# Onda E0 — resumo (3.3.0)

Publicada como 3.3.0 em 2026-12-15. Os relatórios de cada etapa estão nesta pasta (E0.1 a E0.11, mais E0.8-catch).

## Etapas

| Etapa | Tema | Achados |
|---|---|---|
| E0.1 | Rede de proteção dos testes (pasta real de configurações isolada, contrato dos ajustes, testes de hardware marcados) | A-047 |
| E0.2 | Central de Restauração só apaga cópia com releitura confirmada; gravação ordenada da configuração | A-005, A-006, A-008, A-009, A-040, A-061 |
| E0.3 | Elegibilidade única de ajustes, originais gravados antes de alterar, falhas do GAME BOOST no resumo | A-010, A-011, A-037, A-038, A-041, A-043, A-044 |
| E0.4 | Overclock e stress: confirmação, prazos, término dos workers, VRAM | A-001 a A-004, A-012 a A-015, A-068 |
| E0.5 | DNS, prévia de 15 s, OLED | A-007, A-022, A-039 |
| E0.6 | Jogo, agente e hardware: atalho do overlay, IPC, GPU, fans, RGB, catálogo fora da abertura | A-016 a A-021, A-023 a A-025, A-045, A-046, A-054, A-055, A-057 a A-059 |
| E0.7 | Medição, pacote e atualização | A-026 a A-029, A-032, A-033, A-035, A-036, A-042, A-048, A-062, A-066, A-067 |
| E0.8 | Interface e limpeza, mais a revisão dos `catch` vazios (121: 27 com log, 94 justificados) | A-030, A-031, A-049 a A-053, A-056, A-060, A-063 a A-065 |
| E0.9 | Autoteste (`--autoteste` e Configurações › Autoteste) | — |
| E0.10 | Segurança | relatório interno |
| E0.11 | Bandeja e "Iniciar com o Windows" (relato do dono na 3.2.1) | — |

## Integração final

- Conflitos resolvidos na integração: a E0.8 (cancelamento da abertura) sobre a atualização compartilhada da E0.7 (um só `CancellationTokenSource` de vida da janela), a E0.11 sobre a injeção de diálogos da E0.7 e os `catch` sobre a saída em duas fases da E0.8.
- Suítes no conjunto final: 2282 aprovados e 4 ignorados no Core, 75 na interface; build sem avisos; clippy e `cargo test` do agente verdes.
- Consumo no CI sem GPU (run 49444061663): memória da versão nova 106 MB contra 109 MB da 3.2.1; primeira pintura 1624 ms contra 1613 ms (meta 1,5 s ainda não cumprida).

## O que nunca rodou em uso real

Bandeja e "Iniciar com o Windows" depois de reiniciar, UAC do agente, migração da tarefa antiga pelo instalador, overlay, fans, RGB, overclock e sensores com hardware de verdade, leitor de tela. O `--autoteste` no PC do dono é o primeiro passo de conferência.
