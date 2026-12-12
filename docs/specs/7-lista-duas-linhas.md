---
title: Lista em duas linhas
status: review
plan: docs/specs/plan.md#7
baseline: 121dc5ff3b9ce76dd106bba0faceac22435035b2
---

## Intent
A lista de gravações fica escaneável, como no protótipo aprovado (`redesign/prototipo.dc.html`, "Proposto", 2 níveis):
título e, abaixo, quando, duração, avatares dos participantes e tags.

## Code map
- `src/Witnix.App/Views/SidebarView.axaml(.cs)`, `ViewModels/RecordingItem.cs` (participantes já em memória), `MainViewModel.cs`
- Cores de falante do item 3 · `redesign/fatias-e-aceite.md` F3

## Boundaries
- Só a lista da esquerda. Sem pastas, filtro novo ou recolher a barra (itens 9, 11, 16, 18). O bloco de TAGS do rodapé fica.
- Nenhuma ação disponível hoje desaparece do app. Virtualização da lista mantida. NativeAOT (bindings compilados).

## Edge cases
| Caso | Esperado |
|---|---|
| Estado normal (transcrita) | sem ponto nem selo |
| Gravando, na fila, processando, sem texto | indicado com texto, não só cor |
| Sem participantes nomeados, sem tags, sem duração | linha sem buracos nem separadores sobrando |
| Muitos participantes ou tags, título longo | corta com indicação (+N, reticências), tooltip com tudo |
| Grupo de data recolhido com a seleção dentro, busca, gravação nova | a gravação selecionada ou nova fica visível |
| Menu da linha | Renomear (F2) presente; sem Localizar, Desfazer e Refazer (seguem no "..." da gravação) |
| Largura | padrão 320; quem já ajustou mantém a sua; legível na largura mínima |

## Acceptance
- Cada linha mostra título e, abaixo, quando, duração, avatares e tags; estado só na exceção.
- Grupos de data recolhem, lembrados enquanto o app está aberto.
- Temas claro e escuro, pt-BR e en, tudo acionável por teclado.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Capturas com `WITNIX_SCREENSHOTS`, antes e depois, para o usuário aprovar.

## Implementation notes

- Segunda linha: `Meta` · selo de estado · avatares · tags (`SidebarView.axaml`). O selo vem antes dos avatares, diferente do protótipo, para não ser cortado em 220 px.
- `AvatarStack` desenha os avatares num controle só; cor derivada do rótulo por `Voice.ColorIndex`, a mesma função da página (`SPEAKER_NN` → NN, `Remote` → 0, `You` → 1).
- Grupo recolhido esconde tudo menos a gravação selecionada (cobre busca e gravação nova sem expandir o grupo). Lembrado em memória, por chave independente de idioma.
- `Entries` agora é atualizada por diferença, sem `Clear`, preservando contêineres e rolagem.
- Cabeçalho de grupo deixou de ser item desabilitado: não recebe foco nem seleção; setas param nele, esquerda recolhe, direita expande, Enter/Espaço alternam.
- Menu da linha também abre pela tecla de menu (antes não abria pelo teclado) e pelo botão "..." no hover.
- Renomear (F2) edita o título no cabeçalho da gravação, não na linha como no protótipo.
- Largura: 280 salva nos ajustes é lida como "nunca ajustou" (vira 320); arrastar até 280 grava 281.
- Verificação: build Release sem avisos; 466 testes, 445 aprovados, 21 ignorados, 0 falhas. Publicação NativeAOT não testada.

Adiados (revisão):
- F2 vale na janela inteira, inclusive com várias gravações selecionadas.
- Recolher um grupo com várias selecionadas reduz a seleção à atual.
- "Hoje" recolhido continua recolhido depois da meia-noite.
