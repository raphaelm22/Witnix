---
title: Visão de Pastas
status: in-progress
plan: docs/specs/plan.md#11
---

## Intent
A barra lateral alterna entre "Linha do tempo" e "Pastas" sem entrar em configurações. Em "Pastas", dois painéis: a árvore e "Sem pasta".

## Code map
- `src/Witnix.App/Views/SidebarView.axaml(.cs)`, `ViewModels/MainViewModel.cs`, `RecordingItem.cs`, `Core/Recordings/{FolderPath,FolderList}`, `UiSettings`
- `redesign/tecnico.md` D3, D4 e SP1 · `redesign/fatias-e-aceite.md` F6 (critérios 1 e 2) · `redesign/prototipo.dc.html`

## Boundaries
- `ListBox` com a árvore achatada em linhas; sem `TreeView`. Dois `ListBox` num `Grid` com `GridSplitter`.
- A seleção tem um dono só (no ViewModel); os dois painéis a refletem.
- Fora: renomear, mover, apagar e criar subpasta pela árvore (15), arrastar (17), lupa (16), barra de lote (14). A linha e o menu da gravação são os mesmos da Linha do tempo.
- NativeAOT.

## Edge cases
| Caso | Esperado |
|---|---|
| Quem atualiza o app | começa na Linha do tempo |
| Alternar (clique ou `Ctrl+1`/`Ctrl+2`) | mantém a gravação aberta selecionada e visível (expande a pasta dela); modo lembrado |
| Painéis | recolhíveis, com contagem; divisor arrastável e pelo teclado; duplo clique volta a 50%; posição lembrada; painel aberto nunca some (altura mínima) |
| Recolher pasta com gravações selecionadas | as escondidas saem da seleção (Delete não age no que não se vê) |
| `folders.json` ausente, corrompido ou preso | pastas com gravações continuam aparecendo |
| Pasta vazia / 3 níveis / nome longo | aparece; indentada; cortada com tooltip |
| Gravação nova ou movida | a árvore e as contagens se atualizam sem perder o que estava expandido nem a seleção |
| Teclado | setas esquerda/direita recolhem/expandem pasta; Delete numa pasta não faz nada |

## Acceptance
- F6.1 e F6.2, nos dois temas, pt-BR e en, 1240x800 e 960x600. 500 gravações continuam fluidas (lista virtualizada).

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Publish NativeAOT.
