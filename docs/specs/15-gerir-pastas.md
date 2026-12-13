---
title: Gerir pastas (subpastas, renomear, mover, apagar)
status: done
plan: docs/specs/plan.md#15
---

## Intent
A árvore de pastas é gerida pelo app (F7). O risco a evitar é agir sobre a pasta errada. Junto: o menu das caixas de texto no idioma do app.

## Code map
- `Core/Recordings/FolderPath`, `Host/{RecordingStore,HostCore}`, `Contracts/HostApi`, `App/{ViewModels/MainViewModel.FolderTree,Views/SidebarView}`
- `redesign/fatias-e-aceite.md` F7 · `redesign/tecnico.md` D1, D7 · protótipo

## Boundaries
- Só `metadata.json` (campo `folder`) e `folders.json` mudam. Nenhuma ação exclui gravação. Só o Host escreve.
- Arrastar pastas: item 20.

## Acceptance
- AC1: menu da pasta (botão direito, tecla de menu): Nova subpasta (desligado no 3º nível), Renomear (F2), Mover pasta para…, Apagar pasta (Del).
- AC2: renomear na linha; vazio, `/`, `\`, mais de 60 caracteres ou nome de irmã: o erro aparece na linha. Esc ou perder o foco cancela.
- AC3: mover não oferece a própria pasta, as de dentro dela, a mãe atual nem destino que passe de 3 níveis; o Host recusa o mesmo.
- AC4: mover e apagar pedem confirmação com o caminho completo e quantas gravações e subpastas são afetadas (e se inclui a gravação em andamento). Mover para onde há pasta de mesmo nome diz que vai mesclar.
- AC5: apagar sobe o conteúdo para a mãe (no topo: gravações ficam sem pasta); a confirmação diz para onde.
- AC6: renomear, mover e apagar têm Desfazer.
- AC7: metadata ilegível (preso): nada muda e o app diz quais. Falha de escrita no meio: diz quantas ficaram, mantém a pasta antiga e "Tentar de novo" (ou repetir a ação) conclui.
- AC8: o menu das caixas de texto (Recortar, Copiar, Colar) segue o idioma do app, também ao trocá-lo.

## Implementation notes
- Host: `HostCore.Folders.cs`, um só motor (`Reshape`) para renomear, mover e apagar, sob o lock do `RecordingStore`. Ele lê os metadata do disco, não confia na lista do app. Contrato IPC 16 -> 17 (`RelocateFolderAsync`, `RemoveFolderAsync`, `UndoFolderChangeAsync`).
- Ordem (D1): caminhos novos entram em `folders.json`, depois os metadata, e só sem falhas os antigos saem. A mãe da pasta continua listada mesmo que fique vazia.
- `folders.json` ganha `"pending": [{"from","to"}]` enquanto um renomear/mover não termina: repetir não é confundido com nome já usado, também depois de reiniciar.
- Metadata ilegível bloqueia a operação inteira (não dá para saber se a gravação está na pasta). Se nenhuma gravação pôde ser escrita, a lista volta ao que era.
- Escolhas de UI: nova subpasta usa o diálogo do "+" (com o caminho da mãe no título); mover pede confirmação depois de escolher o destino; renomear não pede (a linha é a própria pasta).
- `Delete` numa pasta agora abre a confirmação de apagar a pasta (antes não fazia nada).
- AC8: o tema Fluent lê `StringTextFlyout{Cut,Copy,Paste}Text`; os recursos do app vencem os do tema.
- Revisão (loop 1): o Desfazer devolve `FolderUndo` e avisa quando `folders.json` não pôde ser escrito ("Tentar de novo" conclui); desfazer limpa o `pending` da origem; o mover usa o `merge` dito na confirmação.
