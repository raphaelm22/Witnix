---
title: Arrastar e soltar pastas
status: review
plan: docs/specs/plan.md#20
---

## Intent
Mover uma pasta arrastando (F8.1, F8.2). O risco a evitar é soltar na pasta errada.

## Boundaries
- Reusa o arraste de gravações (spec 17) e o mover de pastas (spec 15): mesma pergunta, mesclagem avisada, Desfazer. Nada novo no Host.
- Reordenar pastas não existe: a ordem é alfabética.

## Acceptance
- AC1: arrastar a linha de uma pasta para outra pasta (ou qualquer linha dentro dela), para o título "Pastas" ou para o espaço abaixo da última linha (topo) pergunta como "Mover pasta para…"; só o sim move.
- AC2: o destino válido é realçado; junto do ponteiro aparecem "Pasta <caminho completo>" e "Mover para <caminho completo>".
- AC3: ela mesma, as de dentro, a mãe atual, "Sem pasta" e o que passaria de 3 níveis não recebem realce, o rótulo diz por quê e soltar não faz nada.
- AC4: pasta fechada abre ao parar sobre ela (nunca a arrastada); a árvore rola perto da borda; Esc cancela.
- AC5: menos de 5 px continua sendo clique (abre e fecha); um arraste não vira clique; pasta sendo renomeada não se arrasta.

## Implementation notes
- Destinos válidos: `MoveTargets`, os mesmos do menu.
- A pasta não é movida por tremor: a própria linha não é destino e, mesmo sobre a vizinha, há a confirmação.
- A linha é um `Button`: o arraste solta a captura do ponteiro para o botão não contar um clique.
- Início, Esc e cursor do sistema só se conferem com mouse real (o headless não tem arraste de sistema).
