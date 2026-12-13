---
title: Lupa que filtra a lista
status: review
plan: docs/specs/plan.md#16
---

## Intent
Uma lupa ao lado de "Linha do tempo | Pastas" filtra só o que está na barra lateral: título, nome de pasta, participantes e tags (F10). O Ctrl+K não muda.

## Boundaries
- Painel como o do protótipo (título, atalho, X, rodapé com contagem, Limpar e Concluir), sem texto explicativo e sem seção de pastas. Pedido do usuário depois de testar; substitui o pedido anterior de tirar título e rodapé.
- O filtro não é salvo. Nada é lido do disco ao filtrar: os participantes já vêm da carga em segundo plano.
- O bloco TAGS do rodapé fica nesta entrega (ver Implementation notes).

## Acceptance
- AC1: a lupa (ou `Ctrl+Shift+F`) abre o painel com texto, participantes (busca e contagem) e tags; a lista muda enquanto se escolhe, nas duas visões.
- AC2: o texto casa título ou nome de pasta, sem diferenciar acento nem maiúscula; entre participantes e entre tags vale qualquer um, entre os grupos todos.
- AC3: filtrada, a barra diz "N de M gravações", mostra um chip removível por critério e "Limpar"; sem resultado, há um estado vazio com "Limpar filtros". A lupa fica marcada com a quantidade.
- AC4: linha escondida pelo filtro sai da seleção; Mover, Tag e Excluir em lote nunca a atingem.
- AC5: na visão Pastas, filtrada, só aparecem as pastas com resultado (ou cujo nome casa, quando só há texto), abertas; ao limpar, a árvore volta como estava.
- AC6: mexer no filtro pelo painel ou pelos chips não troca nem fecha a gravação aberta.

## Implementation notes
- `Core/Search/ListFilter` decide o que casa; `App/ViewModels/MainViewModel.Filter` guarda o filtro; `App/Views/ListFilterPanel` é o painel. A lupa fica na linha das visões: não gasta altura e vale nas duas.
- F10.5 (tirar o bloco TAGS do rodapé) não foi feito: o pedido desta entrega listou a área de tags recolhível entre o que não pode quebrar. Os dois mexem no mesmo filtro: o bloco continua exclusivo (uma tag ou nenhuma), o painel soma tags. A confirmar com o usuário.
- O título `#tag` deu lugar a "N de M gravações" com o chip `#tag`.
- Com a barra estreita, as abas perdem o ícone para o nome caber ao lado da lupa.
- Criar uma pasta limpa o filtro, que a esconderia.
- A cor do avatar de cada pessoa é a da gravação mais recente em que ela está. Sem sombra própria no painel.
