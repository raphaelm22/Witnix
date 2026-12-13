---
title: Atribuir pasta ("Mover para...")
status: in-progress
plan: docs/specs/plan.md#9
---

## Intent
Cada gravação pode morar numa pasta virtual. Base das Pastas; utilizável antes da árvore (item 11).

## Code map
- `src/Witnix.Core/Recordings/` (`FolderPath`, `folders.json`), Host (`RecordingStore`), contrato IPC, App (menu da linha, cabeçalho)
- `redesign/tecnico.md` D1, D2, D7 · `redesign/fatias-e-aceite.md` F6 (critérios 3 a 5)

## Boundaries
- Nada se move no disco. `"folder"` no metadata (ausente = Sem pasta) é a verdade; `folders.json` só lista pastas.
- Escrita só pelo Host. Sem árvore, alternância, renomear/apagar pasta (itens 11 e 15) nem MCP (12). Chaves desconhecidas preservadas.

## Edge cases
| Caso | Esperado |
|---|---|
| Gravação nova (manual ou automática) / continuada | Sem pasta / mantém a pasta |
| Mover durante gravação ou transcrição | sobrevive ao fim |
| Criar pasta no "Mover para..." | 1 a 3 níveis, até 60 caracteres por nome, sem `\`; duplicada sem diferenciar maiúsculas reaproveita |
| `folders.json` ausente, corrompido ou preso | pastas com gravações continuam; nunca gravar vazio sobre arquivo ilegível |
| `folder` inválido no metadata | gravação nunca some; normaliza |
| Desfazer o mover | volta à pasta anterior |

## Acceptance
- Mover uma gravação (ou várias selecionadas) para pasta existente ou nova, pelo menu e pelo cabeçalho, com aviso e Desfazer.
- O cabeçalho mostra a pasta. Nenhum arquivo de áudio ou pasta de gravação muda de lugar.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%.

## Implementation notes
- Core: `FolderPath` (`Parse` normaliza o que vem de arquivo; `TryCreate` recusa o que o usuário digita fora das regras) e
  `FolderList` (leitura de `folders.json`; preso ou ilegível devolve null, não vazio). `RecordingMetadata.Folder`.
- Host: `MoveToFolderAsync` / `UndoMoveAsync`; `folders.json` só é escrito pelo `RecordingStore`, sob o mesmo lock.
  Contrato IPC 13 -> 14.
- A pasta entra em `folders.json` antes do metadata. Preso: não é escrito e o mover acontece assim mesmo. Corrompido: vira
  `folders.json.bak` antes de se gravar um novo. Se nada foi movido, a pasta recém-criada sai da lista.
- Desfazer só devolve o que ainda está no destino (um mover posterior fica) e repõe o texto antigo de `folder` como estava;
  valor que não era texto não é reposto. Rodar duas vezes não muda nada. Falha parcial é avisada e o Desfazer não fica
  disponível de novo (UI sem retry).
- "/" separa níveis no nome digitado; `\` é recusado, com a explicação, sem apagar o que foi digitado.
- "Mover para..." é uma janela própria, com a lista de pastas tirada no momento em que abre. Pelo cabeçalho move a gravação
  aberta; pelo menu da linha, as selecionadas. O aviso some sozinho em 8 s.
- Metadata nunca lido: o cabeçalho não mostra a linha da pasta (não lido não é ausente).
- Teste existente alterado: `The_menu_of_a_row_acts_on_the_selected_recording` passa a esperar "Mover para..." e "Excluir"
  habilitados com várias selecionadas (antes só "Excluir"). `FakeHost` ganhou os dois métodos novos.
- Verification: build Release sem avisos; 540 testes, 0 falhas, 21 ignorados. Linhas alteradas em Core/Host: 98,5% (130/132),
  medido antes do último ajuste de tooltip (só App). Sem testes de GPU. Publicação NativeAOT não verificada.
