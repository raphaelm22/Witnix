---
title: Arrastar gravações para pastas
status: in-review
plan: docs/specs/plan.md#17
---

## Contexto
Item 17, adiantado e só para gravações (F8.1 e F8.2). Pedido do usuário: mover é arrastando; pelo menu informa-se a pasta errada.
Base: spike SP1 (`redesign/tecnico.md`): `DragDrop` do Avalonia, formato só do processo, funciona em NativeAOT.

## Critérios de aceite
- AC1: na visão Pastas, arrastar uma gravação, ou a seleção (os dois painéis), para uma pasta ou para "Sem pasta" move com uma
  chamada e um Desfazer (`MainViewModel.MoveAsync`).
- AC2: destinos: linha de pasta, qualquer linha dentro dela (vale a pasta), e o painel "Sem pasta" inteiro (com o título).
  As linhas que estão sendo
  arrastadas não são destino (um tremor ao clicar não pode mover o resto da seleção). O destino é realçado; fora deles, ou onde
  nada mudaria, não há realce e soltar não faz nada.
- AC3: junto do ponteiro aparecem o que vai (título ou "N gravações"; num destino válido, só as que vão se
  mover) e o caminho completo do destino ("Mover para Clientes › Acme").
- AC4: pasta fechada abre ao parar sobre ela; as duas listas rolam perto da borda; Esc cancela.
- AC5: clique, Ctrl, Shift, menu de contexto, botão "…", teclado e recolher pasta continuam como antes. Apertar sobre uma
  linha já selecionada não reduz a seleção; reduz ao soltar sem arrastar. Gravação em pasta recolhida não está selecionada
  e não vai junto.
- AC6: textos de pasta vazia falam em arrastar (pt-BR e en).

## Fora
Arrastar pastas (depende do item 15). Retirar "Mover para…" (o usuário decide). Arrastar na Linha do tempo: ela não tem pasta
nem "Sem pasta" onde soltar. Toque: o gesto de arrastar continua sendo rolagem.

## Implementation Notes

- O headless do Avalonia não tem arraste de sistema: `SidebarView.RunDrag` é o ponto de troca nos testes, que informam
  "over/drop/leave" à janela. O início pelo `DoDragDropAsync`, o Esc e o cursor só se conferem com mouse real.
- A lista recebe o press normalmente, salvo sobre linha já selecionada (diferente do spike, que tratava todo press): Ctrl e
  Shift continuam sendo os da própria lista.
- Sem filtro por `ClickCount`: apertar logo depois de um clique conta como duplo e impedia o arraste.
- Recolher pasta já desmarcava as linhas escondidas (`Mark`); nada a mudar.
- A camada de overlay não tem tamanho antes do primeiro layout: a posição do rótulo usa `ClientSize` da janela.

- O `Vector` do `DragCompleted` de um `GridSplitter` não é zero num clique sem movimento: a borda da barra lateral compara a largura.
