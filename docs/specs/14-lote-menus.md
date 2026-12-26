---
title: Lote e menus (Mover, Tag, Excluir)
status: done
plan: docs/specs/plan.md#14
---

## Contexto
F8.3 e F8.4 (`redesign/fatias-e-aceite.md`), nas duas visões. O risco a evitar é agir sobre a gravação errada.

## Critérios de aceite
- AC1: cada linha tem uma caixa, à vista só enquanto há lote. O lote começa por "Selecionar" no menu da linha, por Ctrl/Shift+clique
  ou por Espaço. Marcar a primeira escolhe só aquela linha e, fora do menu (AC8), não troca a
  gravação aberta.
- AC2: o lote aparece com 2+ linhas selecionadas (Ctrl, Shift, Ctrl+A) ou com 1 marcada pela caixa. Clique simples, Esc, o X da
  barra, a busca e trocar de visão o encerram.
- AC3: teclado: Espaço marca; havendo lote, as setas só andam.
- AC4: a barra diz quantas e quais (3 nomes numa linha só, com reticências, e "e mais N"; a dica lista até 10 com data). Mover, Tag e Excluir listam as
  gravações antes de agir.
- AC5: só o que está à vista é afetado: recolher data, pasta ou painel e filtrar por tag tiram as escondidas da seleção. Se o filtro
  esconde também a gravação aberta, o lote é encerrado.
- AC6: 10 gravações movidas em 3 ações (Shift+clique, Mover, pasta), com uma chamada e um Desfazer.
- AC7: Tag soma às tags de cada uma que não a tem (o aviso conta só essas); a de metadata ilegível fica de fora e é avisada.
- AC8: o menu vale para a linha em que foi aberto: fora da seleção, ela a substitui; sozinha, é aberta. Com várias, "Mover N
  gravações…" e "Excluir N gravações".

- AC9: a gravação em andamento fica de fora da exclusão, e a confirmação diz isso.
- AC10: em 960x600, com lote e job, a barra do lote e o cancelar do job continuam à vista.

## Fora
Desfazer de tag e de exclusão. Item "Tag" no menu da linha. Shift+clique na própria caixa (marca só ela).

## Implementation Notes
- A linha do tempo deixou de ligar `SelectedItem`: as três listas refletem `MainViewModel.Marked`, como já pedia o D3.
- Excluir só solta o player quando a gravação aberta está entre as excluídas (o lote pode não incluí-la).
- 2026-12-25: a caixa aparecia com o ponteiro e empurrava o título; agora só durante o lote. O cartão do job saiu da barra lateral: o
  andamento e o cancelar ficam no cabeçalho da Conversa da gravação processada.
- Tag usa `SetTagsAsync` uma vez por gravação, relendo só o metadata antes, fora da thread da UI; o contrato IPC não mudou.
