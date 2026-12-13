---
title: Busca global (Ctrl+K)
status: in-progress
plan: docs/specs/plan.md#13
---

## Intent
Ctrl+K acha uma reunião por título, fala, nota ou tag.

## Code map
- Caixa e resultados de busca atuais no App e o que os alimenta (Host/Core) · `redesign/fatias-e-aceite.md` F11 · `redesign/prototipo.dc.html`

## Boundaries
- A busca procura conteúdo nas reuniões. O filtro da lista (lupa, item 16) é outra coisa: não misturar.
- A busca inteligente continua funcionando. Sem índice persistido novo. NativeAOT. Nada de testes pesados de GPU.

## Edge cases
| Caso | Esperado |
|---|---|
| Vários tipos de acerto | agrupados por reunião; título primeiro; termo destacado; pasta, data e duração |
| Acentos e maiúsculas | ignorados |
| Abrir uma fala | abre a gravação e vai até a fala, com destaque |
| "Só em <pasta atual>" | restringe à pasta e subpastas; não aparece sem pasta atual |
| Arquivo preso, corrompido ou ausente | os outros resultados aparecem |
| Digitação rápida / muitas gravações | UI não trava; resultado antigo não sobrescreve o novo |
| Janela de 960 px | a caixa de busca não corta o texto |

## Acceptance
- F11.1 a F11.4, nos dois temas, pt-BR e en.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
