---
title: Cabeçalho compacto, player fixo e tempo de fala
status: in-progress
plan: docs/specs/plan.md#8
baseline: 121dc5ff3b9ce76dd106bba0faceac22435035b2
---

## Intent
A conversa aparece antes: cabeçalho compacto, player sempre visível e tempo de fala por pessoa, como no protótipo
aprovado (`redesign/prototipo.dc.html`, "Proposto").

## Code map
- `src/Witnix.App/Views/RecordingHeaderView.axaml(.cs)`, `MainWindow.axaml`, `ViewModels/RecordingViewModel.cs`, `SegmentViewModel.cs`

## Boundaries
- Não mexer na barra lateral (item 7 está em andamento em paralelo). Sem caminho de pasta (item 9) nem horas clicáveis
  nas notas (item 18). Nenhuma ação de hoje desaparece. NativeAOT.
- Preservar as proteções dos itens 1 e 4: nome/tags digitados não se perdem em recarga; não enviar dado não lido.

## Edge cases
| Caso | Esperado |
|---|---|
| Sem falantes, um falante, mais falantes que cores | barra coerente, sem divisão por zero; percentuais somam 100 |
| Gravação sem texto, gravando, na fila | sem barra de tempo de fala vazia |
| Clicar numa pessoa | filtra as falas dela; clicar de novo limpa |
| Rolar a conversa / voltar ao topo | vozes recolhem e reaparecem, player continua, sem tremer |
| Título longo, muitas tags, 960x600 | sem cortar controles |

## Acceptance
- Em 1240x800 a primeira fala começa antes de 35% da altura.
- Tempo de fala por pessoa com percentuais; clicar filtra. Player com ±15 s sempre visível.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Capturas antes e depois, nos dois temas.
