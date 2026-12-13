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
- Fora: renomear, mover e apagar pasta (15), arrastar (17), lupa (16), barra de lote (14). A linha e o menu da gravação são os mesmos da Linha do tempo.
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
| Área de tags (nos dois modos) | começa em 2 linhas; divisor como o dos painéis (arraste, setas, duplo clique/Enter volta às 2 linhas), altura lembrada; rolagem quando não couberem; lista e painéis nunca somem, inclusive em 960x600; sem tags, nem área nem divisor |
| "+" no título "Pastas" | tooltip, teclado, não recolhe o painel; cria pasta vazia com o campo/validação do "Mover para..."; duplicada reaproveita e revela; expande o caminho e abre o painel; `folders.json` preso: avisa e mantém o digitado |
| Sem nenhuma pasta | frase curta apontando o "+" e o "Mover para..." |
| Divisores (painéis e tags) | puxador visível ao passar o mouse ou focar; cursor de redimensionar |
| Contagens | tooltip diz o que contam (singular/plural) |
| Título "Tags" | seta de recolher igual à dos painéis (clique e teclado), com contagem, nos dois modos; recolhida: só o título, sem divisor, espaço para a lista; lembrado; ao abrir volta à altura salva |

## Acceptance
- F6.1 e F6.2, nos dois temas, pt-BR e en, 1240x800 e 960x600. 500 gravações continuam fluidas (lista virtualizada).

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Publish NativeAOT.

## Implementation notes
- Onde: `ViewModels/MainViewModel.Folders.cs` (modo, árvore achatada, seleção, revelar), `Views/SidebarView` (abas, dois painéis, divisor, reflexo da seleção), `UiSettings` (`FoldersView`, `FoldersSplit`, `FoldersPaneCollapsed`, `LoosePaneCollapsed`). Testes em `FoldersViewTests.cs`.
- Só o modo em uso tem linhas; a Linha do tempo liga em `TimelineItem` para não perder a gravação aberta quando as linhas dela saem.
- "Seleção" é `Marked` (só o que está à vista). A gravação aberta continua no painel direito mesmo recolhida, mas `Delete` nos painéis não age nela; o "Excluir" do menu "..." do cabeçalho age nela, e só leva as marcadas quando ela está entre elas.
- Partida: abre as pastas acima da gravação aberta, sem reabrir painel fechado. Alternar, busca, "Gravando agora" e gravação nova abrem também o painel.
- Gravação marcada que é movida: o destino é aberto (e o painel dele).
- Estado expandido das pastas vale só enquanto o app está aberto; fechadas por padrão.
- Filtro por tag vale nos dois modos: contagens refletem o filtro, pastas sem resultado continuam listadas.
- Contagem de "Pastas" = número de pastas (como no protótipo). Em Pastas saem "Todas as gravações" e o título da lista (só aparece com tag ativa).
- Fora do protótipo nesta fatia: "Recolher todas" no cabeçalho, botão do vazio (15) e textos que falam em arrastar (17).
- "Nova pasta": `IHostApi.CreateFolderAsync` (contrato 16) -> `HostCore.CreateFolder` -> `RecordingStore.AddFolder`; lista corrompida é posta de lado como no mover; janela `NewFolderWindow`.
- Corrigido de passagem: o chevron de grupo recolhido não girava na Linha do tempo (o `RenderTransform` local vence o estilo); agora troca a geometria (`Icon.chevron-right`).
- Tags: `UiSettings.TagsHeight` é a altura só das tags (72 = 2 linhas, mínimo 1 linha). Janela pequena mostra menos sem sobrescrever o escolhido; a lista guarda 120 px e os painéis seus mínimos (`SidebarView.FitTags`). Recolhida em `UiSettings.TagsCollapsed`; seta para cima no teto não salva. Testes em `TagsAreaTests.cs`.
